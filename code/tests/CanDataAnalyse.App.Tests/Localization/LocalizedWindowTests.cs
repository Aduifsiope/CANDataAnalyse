using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Tests.Localization;

[Apartment(ApartmentState.STA)]
public sealed class LocalizedWindowTests
{
    [SetUp]
    public void SetUp()
    {
        var application = Application.Current ?? new Application();
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        LocalizationRuntime.Initialize(
            new LocalizationService(
                application.Resources,
            AppLanguage.SimplifiedChinese));
    }

    [TearDown]
    public void TearDown()
    {
        if (LocalizationRuntime.IsInitialized)
        {
            LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese);
        }
    }

    [Test]
    public void MainWindowSwitchesLanguageWithoutReplacingWorkspaceOrChart()
    {
        var window = new MainWindow();
        var controller = GetPrivateField<MainWorkspaceController>(window, "_controller");
        var chart = GetNamedField<ChartWorkspaceControl>(window, "ChartWorkspace");

        LocalizationRuntime.ChangeLanguage(AppLanguage.English);

        Assert.Multiple(() =>
        {
            Assert.That(window.Title, Is.EqualTo("CAN Data Analysis"));
            Assert.That(
                GetNamedField<Button>(window, "OpenDbcButton").Content,
                Is.EqualTo("Open DBC"));
            Assert.That(
                GetPrivateField<MainWorkspaceController>(window, "_controller"),
                Is.SameAs(controller));
            Assert.That(
                GetNamedField<ChartWorkspaceControl>(window, "ChartWorkspace"),
                Is.SameAs(chart));
        });

        window.Close();
    }

    [Test]
    public void PngWindowRefreshesWhileOpen()
    {
        var window = new PngExportWindow(new Size(1280, 720));

        LocalizationRuntime.ChangeLanguage(AppLanguage.English);

        Assert.Multiple(() =>
        {
            Assert.That(window.Title, Is.EqualTo("Export PNG"));
            Assert.That(
                GetNamedField<RadioButton>(window, "CurrentSizeOption").Content,
                Is.EqualTo("Current size (1280 × 720)"));
        });

        window.Close();
    }

    [Test]
    public void MainWindowExposesLanguageMenuAndUpdatesCheckedLanguage()
    {
        var window = new MainWindow();

        LocalizationRuntime.ChangeLanguage(AppLanguage.English);

        Assert.Multiple(() =>
        {
            Assert.That(
                GetNamedField<Button>(window, "LanguageButton").Content,
                Is.EqualTo("Language / 语言"));
            Assert.That(
                GetNamedField<MenuItem>(window, "EnglishLanguageMenuItem").IsChecked,
                Is.True);
            Assert.That(
                GetNamedField<MenuItem>(window, "ChineseLanguageMenuItem").IsChecked,
                Is.False);
        });

        window.Close();
    }

    [Test]
    public void CsvTemplateEditorRefreshesWhileOpenWithoutLosingEditorInstance()
    {
        var window = new CsvTemplateEditorWindow();
        var name = GetNamedField<TextBox>(window, "TemplateNameTextBox");
        var delimiter = GetNamedField<TextBox>(window, "DelimiterTextBox");
        var multipleData =
            GetNamedField<RadioButton>(window, "MultipleDataFormatRadioButton");
        var timestampSample =
            GetNamedField<TextBox>(window, "TimestampSampleTextBox");
        var extendedAliases =
            GetNamedField<TextBox>(window, "ExtendedFrameAliasesTextBox");
        name.Text = "unsaved-template";
        delimiter.Text = ";";
        multipleData.IsChecked = true;
        timestampSample.Text = "[2026-07-03 09:10:11.123]";
        extendedAliases.Text = "extended, extend, ext, vendor_ext";

        LocalizationRuntime.ChangeLanguage(AppLanguage.English);

        Assert.Multiple(() =>
        {
            Assert.That(window.Title, Is.EqualTo("CSV Template Editor"));
            Assert.That(
                GetNamedField<Button>(window, "SaveTemplateButton").Content,
                Is.EqualTo("Save Template"));
            Assert.That(
                GetNamedField<Button>(window, "StartPreviewTestButton").Content,
                Is.EqualTo("Test Parse"));
            Assert.That(name.Text, Is.EqualTo("unsaved-template"));
            Assert.That(delimiter.Text, Is.EqualTo(";"));
            Assert.That(multipleData.IsChecked, Is.True);
            Assert.That(
                timestampSample.Text,
                Is.EqualTo("[2026-07-03 09:10:11.123]"));
            Assert.That(
                extendedAliases.Text,
                Is.EqualTo("extended, extend, ext, vendor_ext"));
        });

        window.Close();
    }

    [Test]
    public void CsvTemplateEditorShowsLocalizedCurrentTemplateStatus()
    {
        var template = CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Name = "Workspace template"
        };
        var window = new CsvTemplateEditorWindow(initialTemplate: template);
        var status = GetNamedField<TextBlock>(window, "StatusText");

        Assert.That(status.Text, Is.EqualTo("当前模板：Workspace template"));

        LocalizationRuntime.ChangeLanguage(AppLanguage.English);

        Assert.That(status.Text, Is.EqualTo("Current template: Workspace template"));

        window.Close();
    }

    [Test]
    public void CsvTemplateEditorWithoutInitialTemplateKeepsBuiltInStatus()
    {
        var window = new CsvTemplateEditorWindow();
        var status = GetNamedField<TextBlock>(window, "StatusText");

        Assert.That(status.Text, Is.EqualTo("已加载当前 CSV 内置模板。"));

        LocalizationRuntime.ChangeLanguage(AppLanguage.English);

        Assert.That(
            status.Text,
            Is.EqualTo("Loaded the current built-in CSV template."));

        window.Close();
    }

    [Test]
    public void CsvTemplateMatchDetailsDoesNotLeakChineseCoreReasonInEnglish()
    {
        LocalizationRuntime.ChangeLanguage(AppLanguage.English);
        var candidate = new CsvTemplateCandidateResult(
            @"D:\Templates\broken.cantemplate",
            "broken",
            null,
            false,
            null,
            "CSV 模板 JSON 格式无效。",
            CsvTemplateCandidateFailureKind.InvalidTemplate);
        var window = new CsvTemplateMatchDetailsWindow([candidate]);
        var list = GetNamedField<ListView>(window, "CandidateDetailsList");
        var row = list.Items[0];
        var reason = (string)row.GetType()
            .GetProperty("FailureReasonText")!
            .GetValue(row)!;

        Assert.Multiple(() =>
        {
            Assert.That(reason, Does.Contain("invalid").IgnoreCase);
            Assert.That(reason, Does.Not.Contain("模板"));
            Assert.That(reason, Does.Not.Contain("格式无效"));
        });

        window.Close();
    }

    [Test]
    public void MainWindowRendersNoMatchStateInEnglish()
    {
        LocalizationRuntime.ChangeLanguage(AppLanguage.English);
        var window = new MainWindow();
        var controller = GetPrivateField<MainWorkspaceController>(
            window,
            "_controller");
        controller.SetLog("sample.csv", null, null);
        var revision = controller.WorkspaceRevision;
        controller.BeginCsvTemplateDiscovery();
        var candidate = new CsvTemplateCandidateResult(
            @"D:\Templates\broken.cantemplate",
            "broken",
            null,
            false,
            null,
            "CSV 模板 JSON 格式无效。",
            CsvTemplateCandidateFailureKind.InvalidTemplate);
        controller.ApplyCsvTemplateDiscoveryResult(
            new CsvTemplateDiscoveryResult(
                CsvTemplateDiscoveryStatus.NoMatch,
                null,
                Array.Empty<CsvTemplateCandidateResult>(),
                [candidate]),
            revision);

        typeof(AnalysisWorkspaceControl)
            .GetMethod(
                "RefreshCsvMatchStatus",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window.AnalysisWorkspace, [controller.CsvTemplateMatch]);

        var status = GetNamedField<TextBlock>(
            window,
            "CsvMatchStatusText").Text;
        Assert.Multiple(() =>
        {
            Assert.That(status, Does.Contain("No matching template"));
            Assert.That(status, Does.Not.Contain("模板"));
        });

        window.Close();
    }

    [Test]
    public void CsvTemplateIssueDetailsRenderFieldAndDescriptionInEnglish()
    {
        LocalizationRuntime.ChangeLanguage(AppLanguage.English);
        var match = CsvTemplateMatchResult.Failed(
            1,
            0,
            1,
            [new CsvTemplateMatchIssue(
                "帧类型",
                "无法识别帧类型。",
                3,
                "vendor_kind")]);
        var candidate = new CsvTemplateCandidateResult(
            "sample.cantemplate",
            "sample",
            CsvTemplate.CreateCurrentSampleTemplate(),
            true,
            match,
            "无法识别帧类型。",
            CsvTemplateCandidateFailureKind.MatchBelowThreshold);
        var window = new CsvTemplateMatchDetailsWindow([candidate]);
        var issues = GetNamedField<ListView>(window, "IssueDetailsList");
        var row = issues.Items[0];
        var field = (string)row.GetType()
            .GetProperty("FieldNameText")!
            .GetValue(row)!;
        var description = (string)row.GetType()
            .GetProperty("DescriptionText")!
            .GetValue(row)!;

        Assert.Multiple(() =>
        {
            Assert.That(field, Is.EqualTo("Frame Type"));
            Assert.That(description, Does.Contain("not recognized"));
            Assert.That(description, Does.Not.Contain("无法识别"));
        });

        window.Close();
    }

    private static T GetPrivateField<T>(object owner, string name)
    {
        if (owner is MainWindow main) owner = main.AnalysisWorkspace;
        return (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
    }

    private static T GetNamedField<T>(object owner, string name)
        where T : class =>
        owner is MainWindow main ? (T)main.FindName(name) :
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
}
