using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolReportWindowTests
{
    [TestCase(false, 720, 570)]
    [TestCase(true, 540, 530)]
    public void FormatsAreOptInAndReportLanguageDoesNotSwitchTheApplication(bool english, int width, int height)
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var uiLanguage = LocalizationRuntime.Current.CurrentLanguage;
        var window = new ProtocolReportExportWindow(input.Saved.DirectoryPath, input.Definition, input.Saved.Summary) { Width = width, Height = height };
        try
        {
            window.Show(); Assert.That(window.ExportButton.IsEnabled, Is.False);
            Assert.That(window.ExcelBox.IsChecked, Is.Not.True); Assert.That(window.PdfBox.IsChecked, Is.Not.True); Assert.That(window.PassBox.IsChecked, Is.Not.True);
            Assert.That(window.SelectedLanguage, Is.EqualTo(uiLanguage));
            window.ParentBox.Text = Path.Combine(input.Root, "reports"); window.NameBox.Text = "custom:name";
            window.LanguageBox.SelectedIndex = english ? 0 : 1;
            Assert.That(window.NameBox.Text, Is.EqualTo("custom:name")); Assert.That(window.Preview.Text, Does.EndWith("custom_name"));
            Assert.That(LocalizationRuntime.Current.CurrentLanguage, Is.EqualTo(uiLanguage));
            window.ExcelBox.IsChecked = true;
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m25-phase-5"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(output, english ? "export-en-540.png" : "export-zh-720.png"));
            window.ExportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ProtocolEvidenceReviewTests.Until(() => window.Result is not null);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            using var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(window.Result!.DirectoryPath, "report.json")));
            Assert.That(manifest.RootElement.GetProperty("ReportLanguage").GetString(), Is.EqualTo(english ? "zh-CN" : "en-US"));
            Assert.That(LocalizationRuntime.Current.CurrentLanguage, Is.EqualTo(uiLanguage));
            Assert.That(window.Result.Files.Single(), Does.EndWith(".xlsx"));
        }
        finally { await window.DisposeAsync(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    [Test]
    public void ActualHistoryWindowExposesExportOnlyAfterFinalResultsLoadAndClosingCancels()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var parent = new ProtocolTestWindow();
        try
        {
            parent.Show(); var button = (Button)parent.FindName("ExportReportsButton"); Assert.That(button.IsEnabled, Is.False);
            await parent.OpenResultsAsync(input.Saved.DirectoryPath); Assert.That(button.IsEnabled, Is.True);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var dialog = parent.OwnedWindows.OfType<ProtocolReportExportWindow>().Single(); dialog.ParentBox.Text = Path.Combine(input.Root, "reports");
            dialog.ExcelBox.IsChecked = dialog.PdfBox.IsChecked = true;
            var running = dialog.ExportAsync(); dialog.Close(); await running;
            await ProtocolEvidenceReviewTests.Until(() => !dialog.IsVisible);
            Assert.That(Directory.Exists(dialog.ParentBox.Text) && Directory.GetDirectories(dialog.ParentBox.Text, ".report-*").Length > 0, Is.False);
        }
        finally { await parent.DisposeForTestsAsync(); parent.Close(); }
    });
}
