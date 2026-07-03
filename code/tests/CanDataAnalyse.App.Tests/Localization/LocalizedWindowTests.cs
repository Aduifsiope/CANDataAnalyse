using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Exporting;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Workspace;

namespace CanDataAnalyse.App.Tests.Localization;

[Apartment(ApartmentState.STA)]
public sealed class LocalizedWindowTests
{
    [SetUp]
    public void SetUp()
    {
        var application = Application.Current ?? new Application();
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
        name.Text = "unsaved-template";
        delimiter.Text = ";";
        multipleData.IsChecked = true;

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
        });

        window.Close();
    }

    private static T GetPrivateField<T>(object owner, string name) =>
        (T)owner.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(owner)!;

    private static T GetNamedField<T>(object owner, string name)
        where T : class =>
        (T)owner.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(owner)!;
}
