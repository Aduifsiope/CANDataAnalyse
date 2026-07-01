# Milestone 15 Localization Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add immediate Simplified Chinese and English switching across the complete WPF application, persist the selection in the application root, and localize UI and export text without changing engineering data.

**Architecture:** Use paired WPF resource dictionaries for fixed text and a testable `LocalizationService` for runtime lookup, formatted messages, and language-change notification. Bootstrap the service before `MainWindow` is created, persist only the language code in root `settings.json`, and refresh dynamic C# text in already-open views without rebuilding their state.

**Tech Stack:** .NET 8, WPF `ResourceDictionary`, `System.Text.Json`, NUnit, existing ScottPlot.WPF 5.1.58.

---

## File Structure

Create:

- `code/src/CanDataAnalyse.App/Localization/AppLanguage.cs`: supported language enum and culture-code conversion.
- `code/src/CanDataAnalyse.App/Localization/ILocalizationService.cs`: lookup, formatting, switching, and notification contract.
- `code/src/CanDataAnalyse.App/Localization/LocalizationService.cs`: resource-dictionary switching and missing-key behavior.
- `code/src/CanDataAnalyse.App/Localization/LocalizationRuntime.cs`: application-wide initialized service reference for the existing non-DI application.
- `code/src/CanDataAnalyse.App/Localization/LanguagePreferenceStore.cs`: root `settings.json` read and atomic write.
- `code/src/CanDataAnalyse.App/Localization/LanguageResolver.cs`: saved/system/fallback precedence.
- `code/src/CanDataAnalyse.App/Localization/LocalizationKeys.cs`: stable keys used by C#.
- `code/src/CanDataAnalyse.App/Resources/Localization/Strings.zh-CN.xaml`: Chinese text.
- `code/src/CanDataAnalyse.App/Resources/Localization/Strings.en-US.xaml`: English text.
- `code/tests/CanDataAnalyse.App.Tests/Localization/LanguagePreferenceStoreTests.cs`
- `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizationResourceTests.cs`
- `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizationServiceTests.cs`
- `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizedWindowTests.cs`
- `code/tests/CanDataAnalyse.App.Tests/Localization/HardcodedUiTextTests.cs`

Modify:

- `code/src/CanDataAnalyse.App/App.xaml`
- `code/src/CanDataAnalyse.App/App.xaml.cs`
- `code/src/CanDataAnalyse.App/MainWindow.xaml`
- `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
- `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml`
- `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`
- `code/src/CanDataAnalyse.App/Workspace/SignalTreeMessageItem.cs`
- `code/src/CanDataAnalyse.App/Workspace/SignalTreeSignalItem.cs`
- `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportCoordinator.cs`
- `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportPreflight.cs`
- `code/src/CanDataAnalyse.App/Workspace/CsvTemplateMatchService.cs`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml.cs`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateSelectionWindow.xaml`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateSelectionWindow.xaml.cs`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateFileNameWindow.xaml`
- `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateFileNameWindow.xaml.cs`
- `code/src/CanDataAnalyse.App/Exporting/PngExportWindow.xaml`
- `code/src/CanDataAnalyse.App/Exporting/PngExportWindow.xaml.cs`
- `code/src/CanDataAnalyse.App/Exporting/ExcelDataExporter.cs`
- existing App tests under `code/tests/CanDataAnalyse.App.Tests`.

## Task 1: Language Model, Resolution, and Root Settings

**Files:**
- Create: `code/src/CanDataAnalyse.App/Localization/AppLanguage.cs`
- Create: `code/src/CanDataAnalyse.App/Localization/LanguageResolver.cs`
- Create: `code/src/CanDataAnalyse.App/Localization/LanguagePreferenceStore.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/LanguagePreferenceStoreTests.cs`

- [ ] **Step 1: Write failing precedence and persistence tests**

```csharp
[TestCase("en-US", "zh-CN", AppLanguage.English)]
[TestCase("zh-CN", "en-US", AppLanguage.SimplifiedChinese)]
[TestCase(null, "en-US", AppLanguage.English)]
[TestCase(null, "fr-FR", AppLanguage.SimplifiedChinese)]
public void ResolveUsesSavedThenSystemThenChineseFallback(
    string? saved,
    string system,
    AppLanguage expected)
{
    Assert.That(
        LanguageResolver.Resolve(saved, CultureInfo.GetCultureInfo(system)),
        Is.EqualTo(expected));
}

[Test]
public void StoreRoundTripsLanguageAndPreservesOtherSettings()
{
    var directory = CreateTemporaryDirectory();
    File.WriteAllText(
        Path.Combine(directory, "settings.json"),
        """{"theme":"default"}""");
    var store = new LanguagePreferenceStore(directory);

    store.Save(AppLanguage.English);

    Assert.Multiple(() =>
    {
        Assert.That(store.Load(), Is.EqualTo("en-US"));
        Assert.That(
            File.ReadAllText(Path.Combine(directory, "settings.json")),
            Does.Contain("\"theme\""));
    });
}
```

- [ ] **Step 2: Run tests and verify RED**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~LanguagePreferenceStoreTests"
```

Expected: compilation fails because the localization types do not exist.

- [ ] **Step 3: Implement the language model and resolver**

```csharp
public enum AppLanguage
{
    SimplifiedChinese,
    English
}

public static class AppLanguageExtensions
{
    public static string ToCultureName(this AppLanguage language) =>
        language == AppLanguage.English ? "en-US" : "zh-CN";

    public static bool TryParse(string? value, out AppLanguage language)
    {
        language = value?.Equals("en-US", StringComparison.OrdinalIgnoreCase) == true
            ? AppLanguage.English
            : AppLanguage.SimplifiedChinese;
        return value is not null &&
            (value.Equals("zh-CN", StringComparison.OrdinalIgnoreCase) ||
             value.Equals("en-US", StringComparison.OrdinalIgnoreCase));
    }
}

public static class LanguageResolver
{
    public static AppLanguage Resolve(string? saved, CultureInfo systemCulture)
    {
        if (AppLanguageExtensions.TryParse(saved, out var selected))
        {
            return selected;
        }

        return systemCulture.Name.Equals("en-US", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.English
            : AppLanguage.SimplifiedChinese;
    }
}
```

Implement `LanguagePreferenceStore` with `JsonNode`, updating only the `language` property. Write `settings.json.tmp`, then replace `settings.json` with `File.Move(temp, target, true)`. `Load()` returns `null` for missing, malformed, or unsupported files.

- [ ] **Step 4: Run tests and verify GREEN**

Run the Task 1 filter. Expected: all Task 1 tests pass.

- [ ] **Step 5: Commit**

```powershell
git add code/src/CanDataAnalyse.App/Localization code/tests/CanDataAnalyse.App.Tests/Localization/LanguagePreferenceStoreTests.cs
git commit -m "milestone 15: add language preference foundation"
```

## Task 2: Resource Catalog and Runtime Switching

**Files:**
- Create: `code/src/CanDataAnalyse.App/Localization/ILocalizationService.cs`
- Create: `code/src/CanDataAnalyse.App/Localization/LocalizationService.cs`
- Create: `code/src/CanDataAnalyse.App/Localization/LocalizationRuntime.cs`
- Create: `code/src/CanDataAnalyse.App/Localization/LocalizationKeys.cs`
- Create: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.zh-CN.xaml`
- Create: `code/src/CanDataAnalyse.App/Resources/Localization/Strings.en-US.xaml`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizationResourceTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizationServiceTests.cs`

- [ ] **Step 1: Write failing resource parity and switching tests**

```csharp
[Test]
public void ChineseAndEnglishResourcesHaveIdenticalKeys()
{
    var chinese = LoadDictionary("Strings.zh-CN.xaml");
    var english = LoadDictionary("Strings.en-US.xaml");
    Assert.That(english.Keys.Cast<object>(), Is.EquivalentTo(chinese.Keys.Cast<object>()));
}

[Test]
public void SwitchingLanguageRaisesOneEventAndFormatsParameters()
{
    var resources = new ResourceDictionary();
    var service = LocalizationService.CreateForTests(resources);
    var changed = 0;
    service.CultureChanged += (_, _) => changed++;

    service.ChangeLanguage(AppLanguage.English);

    Assert.Multiple(() =>
    {
        Assert.That(changed, Is.EqualTo(1));
        Assert.That(service.Format(LocalizationKeys.FollowAddedLines, 5), Is.EqualTo("Added 5 lines"));
    });
}

[Test]
public void MissingKeyReturnsVisiblePlaceholder()
{
    var service = LocalizationService.CreateForTests(new ResourceDictionary());
    Assert.That(service.GetString("Missing.Key"), Is.EqualTo("[Missing:Missing.Key]"));
}
```

- [ ] **Step 2: Run tests and verify RED**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~LocalizationResourceTests|FullyQualifiedName~LocalizationServiceTests"
```

Expected: compilation fails because the service and resource files do not exist.

- [ ] **Step 3: Implement the service contract**

```csharp
public interface ILocalizationService
{
    AppLanguage CurrentLanguage { get; }
    event EventHandler? CultureChanged;
    string GetString(string key);
    string Format(string key, params object?[] arguments);
    void ChangeLanguage(AppLanguage language);
}
```

`LocalizationService.ChangeLanguage()` must:

1. Load the complete target dictionary.
2. Reject it before mutation if required keys are missing.
3. Remove only the previous localization dictionary from `Application.Resources.MergedDictionaries`.
4. Add the target dictionary.
5. update `CurrentLanguage` and `CultureInfo.CurrentUICulture`.
6. Raise one `CultureChanged` event.

`Format()` must use `CultureInfo.InvariantCulture` so number formatting does not change with UI language.

- [ ] **Step 4: Add initial paired resources and stable C# keys**

The first resource batch must include bootstrap, language menu, generic dialog, and format keys:

```xml
<sys:String x:Key="App.Title">CAN 数据分析</sys:String>
<sys:String x:Key="Main.Language.Button">语言 / Language</sys:String>
<sys:String x:Key="Language.Chinese">简体中文</sys:String>
<sys:String x:Key="Language.English">English</sys:String>
<sys:String x:Key="Dialog.Error.Title">错误</sys:String>
<sys:String x:Key="Dialog.Warning.Title">警告</sys:String>
<sys:String x:Key="Common.Cancel">取消</sys:String>
<sys:String x:Key="Follow.AddedLines">新增 {0} 行</sys:String>
```

The English dictionary uses the same keys and English values, including `Added {0} lines`.

- [ ] **Step 5: Run tests and commit**

Expected: Task 2 tests pass.

```powershell
git add code/src/CanDataAnalyse.App/Localization code/src/CanDataAnalyse.App/Resources/Localization code/tests/CanDataAnalyse.App.Tests/Localization
git commit -m "milestone 15: add runtime localization resources"
```

## Task 3: Application Bootstrap and Language Menu

**Files:**
- Modify: `code/src/CanDataAnalyse.App/App.xaml`
- Modify: `code/src/CanDataAnalyse.App/App.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizedWindowTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWindowLayoutTests.cs`

- [ ] **Step 1: Write failing startup and menu tests**

```csharp
[Test]
public void MainWindowExposesConfirmedLanguageMenuOnToolbarRight()
{
    var window = new MainWindow();
    Assert.Multiple(() =>
    {
        Assert.That(Find<Button>(window, "LanguageButton"), Is.Not.Null);
        Assert.That(Find<MenuItem>(window, "ChineseLanguageMenuItem"), Is.Not.Null);
        Assert.That(Find<MenuItem>(window, "EnglishLanguageMenuItem"), Is.Not.Null);
    });
}

[Test]
public void SwitchingLanguageKeepsWorkspaceControllerAndChartInstance()
{
    var window = new MainWindow();
    var controller = ReadPrivateField(window, "_controller");
    var chart = Find<ChartWorkspaceControl>(window, "ChartWorkspace");

    LocalizationRuntime.Current.ChangeLanguage(AppLanguage.English);

    Assert.Multiple(() =>
    {
        Assert.That(ReadPrivateField(window, "_controller"), Is.SameAs(controller));
        Assert.That(Find<ChartWorkspaceControl>(window, "ChartWorkspace"), Is.SameAs(chart));
        Assert.That(window.Title, Is.EqualTo("CAN Data Analysis"));
    });
}
```

- [ ] **Step 2: Run tests and verify RED**

Run the `LocalizedWindowTests` and `MainWindowLayoutTests` filters. Expected: language controls are missing and title does not change.

- [ ] **Step 3: Bootstrap before StartupUri creates MainWindow**

Override `App.OnStartup`:

```csharp
protected override void OnStartup(StartupEventArgs e)
{
    var store = new LanguagePreferenceStore(AppContext.BaseDirectory);
    var language = LanguageResolver.Resolve(
        store.Load(),
        CultureInfo.CurrentUICulture);
    LocalizationRuntime.Initialize(
        new LocalizationService(Resources, language),
        store);
    base.OnStartup(e);
}
```

`LocalizationRuntime.ChangeLanguage()` calls the service first and persists only after a successful switch. Catch `IOException` and `UnauthorizedAccessException`, retain the selected language, and expose a localized warning for the main window to display.

- [ ] **Step 4: Add the confirmed toolbar-right menu**

Use a right-docked rounded button:

```xml
<Button x:Name="LanguageButton"
        DockPanel.Dock="Right"
        Content="{DynamicResource Main.Language.Button}"
        Click="LanguageButton_Click">
    <Button.ContextMenu>
        <ContextMenu>
            <MenuItem x:Name="ChineseLanguageMenuItem"
                      Header="简体中文"
                      Tag="zh-CN"
                      IsCheckable="True"
                      Click="LanguageMenuItem_Click" />
            <MenuItem x:Name="EnglishLanguageMenuItem"
                      Header="English"
                      Tag="en-US"
                      IsCheckable="True"
                      Click="LanguageMenuItem_Click" />
        </ContextMenu>
    </Button.ContextMenu>
</Button>
```

The click handler opens the context menu. The menu handler changes language and updates check marks without recreating the window.

- [ ] **Step 5: Convert bootstrap-visible MainWindow text**

Convert `Title`, toolbar actions, signal-panel title, empty-state labels, and language entry to `DynamicResource`. Add a `RefreshLocalizedText()` method for C#-computed text and subscribe/unsubscribe to `CultureChanged` on `Loaded`/`Closed`.

- [ ] **Step 6: Run tests and commit**

```powershell
git add code/src/CanDataAnalyse.App/App.xaml code/src/CanDataAnalyse.App/App.xaml.cs code/src/CanDataAnalyse.App/MainWindow.xaml code/src/CanDataAnalyse.App/MainWindow.xaml.cs code/tests/CanDataAnalyse.App.Tests
git commit -m "milestone 15: add immediate language switching"
```

## Task 4: Main Workspace, Imports, Dialogs, and Follow Status

**Files:**
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/Workspace/SignalTreeMessageItem.cs`
- Modify: `code/src/CanDataAnalyse.App/Workspace/SignalTreeSignalItem.cs`
- Modify: `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportCoordinator.cs`
- Modify: `code/src/CanDataAnalyse.App/Workspace/WorkspaceImportPreflight.cs`
- Modify: `code/src/CanDataAnalyse.App/Workspace/CsvTemplateMatchService.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizedWindowTests.cs`
- Test: existing Workspace tests

- [ ] **Step 1: Write failing dynamic-state tests**

Cover both languages for:

- file status with DBC/log/template names preserved;
- selected signal count;
- parse progress and diagnostic summary;
- drag-import candidate type and rejection text;
- CSV template validation states;
- follow states: stopped, waiting, paused-latest, temporary read failure, truncated file;
- replacement confirmation and blocking error dialogs.

Representative assertion:

```csharp
[Test]
public void FileStatusTranslatesLabelsButPreservesFileNames()
{
    var window = CreateLoadedWorkspace("battery.dbc", "run.asc");
    LocalizationRuntime.Current.ChangeLanguage(AppLanguage.English);

    Assert.That(
        Find<TextBlock>(window, "FileStatusText").Text,
        Is.EqualTo("DBC: battery.dbc   Log: run.asc   Template: Not applicable"));
}
```

- [ ] **Step 2: Run the focused tests and verify RED**

Expected: status and dialogs remain Chinese after switching to English.

- [ ] **Step 3: Replace complete MainWindow fixed-text inventory**

Move every user-visible `Title`, `Content`, `Text`, `ToolTip`, dialog title, file filter, status sentence, and error sentence to resource keys. Keep protocol literals `DBC`, `CSV`, `ASC`, `CAN ID`, `DLC`, `Data`, `PNG`, and `Excel` unchanged inside localized format strings.

Replace sentence concatenation with formats:

```csharp
FileStatusText.Text = _localization.Format(
    LocalizationKeys.MainFileStatus,
    databaseDisplayName,
    logDisplayName,
    templateDisplayName);
```

- [ ] **Step 4: Remove localized display text from workspace models**

`SignalTreeMessageItem` and `SignalTreeSignalItem` must expose state, not Chinese display strings. Replace stored `CoverageText` with `IsMissingInLatestLog`; XAML uses a dynamic resource shown by a trigger. Import/preflight operation results must expose stable error codes and arguments, with MainWindow formatting them through `ILocalizationService`.

- [ ] **Step 5: Refresh current dynamic state on CultureChanged**

`MainWindow.RefreshLocalizedText()` must call the existing state refresh methods for file status, progress, CSV match, follow availability, selection count, diagnostics, and drag overlay. It must not call `SetSources`, `ResetView`, file loading, parsing, or follow start/stop methods.

- [ ] **Step 6: Run Workspace and localization tests, then commit**

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Workspace|FullyQualifiedName~LocalizedWindowTests"
git add code/src/CanDataAnalyse.App/MainWindow* code/src/CanDataAnalyse.App/Workspace code/tests/CanDataAnalyse.App.Tests
git commit -m "milestone 15: localize workspace and follow states"
```

## Task 5: Chart Workspace and Measurement UI

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml`
- Modify: `code/src/CanDataAnalyse.App/Charting/ChartWorkspaceControl.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/Charting/ScottPlotChartAdapter.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Charting/ChartWorkspaceInteractionTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizedWindowTests.cs`

- [ ] **Step 1: Write failing chart switching tests**

```csharp
[Test]
public void OpenChartControlRefreshesFixedAndComputedTextImmediately()
{
    var control = CreateChartWithOneSeries("MotorSpeed", "rpm");
    LocalizationRuntime.Current.ChangeLanguage(AppLanguage.English);

    Assert.Multiple(() =>
    {
        Assert.That(ReadText(control, "LegendTitleText"), Is.EqualTo("Signal / Current Value"));
        Assert.That(ReadText(control, "FitXAxisButton"), Is.EqualTo("Fit X"));
        Assert.That(ReadSignalName(control), Is.EqualTo("MotorSpeed"));
        Assert.That(ReadSignalUnit(control), Is.EqualTo("rpm"));
    });
}
```

Also assert measurement labels, line-width popup, Y-axis limit warning, mixed-unit warning, overlay/stacked mode, reset, and empty state.

- [ ] **Step 2: Run chart tests and verify RED**

Expected: fixed chart text remains Chinese.

- [ ] **Step 3: Convert XAML fixed text and refresh computed text**

Use `DynamicResource` for chart toolbar and legend labels. Subscribe the control on `Loaded`, unsubscribe on `Unloaded`, and reformat A/B/DeltaT, DeltaY, automatic/manual range, line width, warnings, and empty state without rebuilding plots.

- [ ] **Step 4: Localize only ScottPlot-owned fixed labels**

Pass localized axis titles and fixed annotations into `ScottPlotChartAdapter`. Preserve signal names, units, numeric formatting, time formatting, viewport, plottable instances, visibility, physical Y-axis assignment, line width, and marker state.

- [ ] **Step 5: Run chart tests and commit**

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Chart"
git add code/src/CanDataAnalyse.App/Charting code/tests/CanDataAnalyse.App.Tests/Charting
git commit -m "milestone 15: localize chart analysis ui"
```

## Task 6: CSV Template Windows

**Files:**
- Modify: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateEditorWindow.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateSelectionWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateSelectionWindow.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateFileNameWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/CsvTemplates/CsvTemplateFileNameWindow.xaml.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Localization/LocalizedWindowTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Workspace/MainWindowLayoutTests.cs`

- [ ] **Step 1: Write failing open-window refresh tests**

Open all three windows, switch to English, and assert titles, section labels, timestamp descriptions/examples, optional-format guidance, Data mode labels, preview actions, diagnostics, save actions, selection actions, and validation messages refresh immediately.

Assert that template name, delimiter, column names, format strings, selected CSV path, and preview source values are unchanged.

- [ ] **Step 2: Run tests and verify RED**

Expected: open CSV windows retain Chinese fixed text.

- [ ] **Step 3: Convert editor and child windows**

Use `DynamicResource` for XAML fixed text. Add `RefreshLocalizedText()` to reformat:

- selected CSV path state;
- preview row/error counts;
- save success/failure;
- duplicate/invalid template names;
- timestamp examples and optional format hints;
- template-list empty and selected states.

The timestamp format values and protocol field labels `CAN ID`, `DLC`, `Data`, and `Data0..Data7` remain unchanged.

- [ ] **Step 4: Verify no state reset**

Switch language while unsaved editor values exist and assert every input field and selected timestamp/Data mode remains unchanged.

- [ ] **Step 5: Run tests and commit**

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~CsvTemplate|FullyQualifiedName~LocalizedWindowTests"
git add code/src/CanDataAnalyse.App/CsvTemplates code/tests/CanDataAnalyse.App.Tests
git commit -m "milestone 15: localize csv template workflow"
```

## Task 7: PNG and Excel Export Localization

**Files:**
- Modify: `code/src/CanDataAnalyse.App/Exporting/PngExportWindow.xaml`
- Modify: `code/src/CanDataAnalyse.App/Exporting/PngExportWindow.xaml.cs`
- Modify: `code/src/CanDataAnalyse.App/Exporting/ExcelDataExporter.cs`
- Modify: `code/src/CanDataAnalyse.App/MainWindow.xaml.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Exporting/PngExportWindowTests.cs`
- Test: `code/tests/CanDataAnalyse.App.Tests/Exporting/ExcelDataExportTests.cs`

- [ ] **Step 1: Write failing bilingual export tests**

For PNG options, switch language with the window open and verify title, size choices, cancel/export buttons, and current-size format.

For Excel, export once per language, open the ZIP package, and assert:

```csharp
Assert.That(chineseWorkbookXml, Does.Contain("name=\"曲线数据\""));
Assert.That(chineseWorkbookXml, Does.Contain("name=\"信号说明\""));
Assert.That(englishWorkbookXml, Does.Contain("name=\"Curve Data\""));
Assert.That(englishWorkbookXml, Does.Contain("name=\"Signal Info\""));
Assert.That(englishDescriptionXml, Does.Contain("MotorSpeed"));
Assert.That(englishDescriptionXml, Does.Contain("rpm"));
```

Also verify the real/interpolated legend sentence and description headers are localized, while signal/message/unit values are byte-for-byte unchanged.

- [ ] **Step 2: Run export tests and verify RED**

Expected: English exports still contain Chinese Sheet names and headers.

- [ ] **Step 3: Localize PNG window**

Use dynamic resources and refresh the formatted current-size option:

```csharp
CurrentSizeOption.Content = _localization.Format(
    LocalizationKeys.PngCurrentSize,
    _currentWidth,
    _currentHeight);
```

- [ ] **Step 4: Inject export text into ExcelDataExporter**

Keep `maxSheetRows` as the first constructor parameter for compatibility and add localization:

```csharp
public ExcelDataExporter(
    int maxSheetRows = ExcelSingleSheetRowLimit,
    ILocalizationService? localization = null)
{
    _maxSheetRows = maxSheetRows;
    _localization = localization ?? LocalizationRuntime.Current;
}
```

Use resource values in workbook Sheet names, data legend, time header, description headers, frame-format display, no-data error, and row-limit error. Continue XML escaping every localized value.

- [ ] **Step 5: Run export tests and commit**

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Export"
git add code/src/CanDataAnalyse.App/Exporting code/src/CanDataAnalyse.App/MainWindow.xaml.cs code/tests/CanDataAnalyse.App.Tests/Exporting
git commit -m "milestone 15: localize png and excel export"
```

## Task 8: Completeness Guard and Full Acceptance

**Files:**
- Create: `code/tests/CanDataAnalyse.App.Tests/Localization/HardcodedUiTextTests.cs`
- Modify: both localization dictionaries
- Modify: any App file reported by the guard

- [ ] **Step 1: Add resource key and placeholder parity checks**

Parse both dictionaries and compare:

- key sets;
- composite-format placeholder indexes;
- nonempty values;
- duplicate keys.

Every constant in `LocalizationKeys` must exist in both dictionaries.

- [ ] **Step 2: Add a fixed-text source guard**

Scan App XAML attributes `Title`, `Content`, `Text`, `ToolTip`, and `Header`. Accept only:

- `{Binding ...}`;
- `{DynamicResource ...}`;
- empty values;
- protocol literals explicitly listed in the test: `DBC`, `CSV`, `ASC`, `CAN ID`, `DLC`, `Data`, `Data0..Data7`, `PNG`, `Excel`, `A`, `B`, `ΔT`, `ΔY`, `Y`.

Scan App C# user-facing calls and fail on Chinese literals in `MessageBox.Show`, dialog `Title`, dialog `Filter`, and assignments to `.Text`, `.Content`, or window `.Title`.

- [ ] **Step 3: Run the guard and migrate every reported user-visible literal**

Run:

```powershell
dotnet test code/tests/CanDataAnalyse.App.Tests/CanDataAnalyse.App.Tests.csproj --no-restore --filter "FullyQualifiedName~Localization"
```

Expected: all localization tests pass with no missing or unmatched keys.

- [ ] **Step 4: Run complete automated verification**

```powershell
dotnet test code/CANDataAnalyse.sln --no-restore
dotnet build code/CANDataAnalyse.sln --no-restore
& 'D:\software\Git\cmd\git.exe' -c safe.directory='D:/aTemporaryProject/CANDataAnalyse' diff --check
```

Expected:

- Core and App tests all pass.
- Build reports 0 errors.
- `git diff --check` reports no whitespace errors.

- [ ] **Step 5: Perform manual bilingual acceptance**

Verify:

1. First launch under Chinese, English, and unsupported system cultures.
2. Language menu A switches both directions.
3. Main workspace with DBC/log/template, selected signals, generated curves, zoom, A/B cursors, line widths, Y axes, and follow state does not reset.
4. Open CSV editor, template selection, PNG export, and Excel export UI refresh immediately.
5. Root `settings.json` survives restart.
6. Read-only application root shows a warning but keeps the selected language.
7. Chinese and English Excel files have correct Sheet names and unchanged DBC data.

- [ ] **Step 6: Commit the completeness pass**

```powershell
git add code/src/CanDataAnalyse.App code/tests/CanDataAnalyse.App.Tests
git commit -m "milestone 15: enforce localization completeness"
```

## Version Management

- Work only on `codex/milestone-15-localization`.
- Keep implementation local; do not push GitHub.
- The design baseline is commit `6e7ce02`.
- Do not merge to `master` until M15 review and manual bilingual acceptance pass.
