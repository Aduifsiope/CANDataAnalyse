using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using ScottPlot;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolEvidenceReviewWindowTests
{
    [TestCase(false, 1320, 880)]
    [TestCase(true, 980, 720)]
    public void VerifiedReviewRendersRealCurvesRawFramesAndRelativeCursors(bool english, int width, int height)
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(true);
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var window = new ProtocolEvidenceReviewWindow(input.Request()) { Width = width, Height = height };
        try
        {
            window.Show(); await window.LoadReviewAsync();
            Assert.That(window.Review, Is.Not.Null, window.StatusText);
            Assert.That(window.RawGrid.Items, Has.Count.EqualTo(4));
            Assert.That(window.Chart.HasVisibleSeries, Is.True);
            Assert.That(window.StatusText, Does.Contain(ProtocolTestUi.Text("Test.Review.Verified")));
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var cursors = ((TextBlock)window.Chart.FindName("MeasurementCursorStatusText")).Text;
            Assert.That(cursors, Does.Not.Contain("1970"));
            Assert.That(cursors, Does.Contain("0.01 s"));
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m25-phase-4"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(output, english ? "review-en-980.png" : "review-zh-1320.png"));
            var plot = (ScottPlot.WPF.WpfPlot)window.Chart.FindName("PlotControl");
            var lines = plot.Plot.GetPlottables<ScottPlot.Plottables.SignalXY>().ToArray();
            Assert.That(lines, Has.Length.EqualTo(2));
            Assert.That(lines[1].Data.Count, Is.EqualTo(3));
            Assert.That(lines[1].Data.GetAxisLimits().Bottom, Is.EqualTo(11));
            Assert.That(lines[1].Data.GetAxisLimits().Top, Is.EqualTo(13));
            var imagePath = Path.Combine(output, english ? "plot-en.png" : "plot-zh.png");
            var cursorsOnPlot = plot.Plot.GetPlottables<ScottPlot.Plottables.VerticalLine>().ToArray();
            foreach (var cursor in cursorsOnPlot) cursor.IsVisible = false;
            plot.Multiplot.SavePng(imagePath, width, 600);
            foreach (var cursor in cursorsOnPlot) cursor.IsVisible = true;
            using var bitmap = SkiaSharp.SKBitmap.Decode(imagePath);
            var rect = plot.Plot.LastRender.DataRect;
            var orange = 0;
            for (var y = (int)rect.Top + 2; y < (int)rect.Bottom - 2; y++)
                for (var x = (int)rect.Left + 2; x < (int)rect.Right - 2; x++)
                { var pixel = bitmap.GetPixel(x, y); if (pixel.Red > 200 && pixel.Green is > 80 and < 130 && pixel.Blue < 40) orange++; }
            Assert.That(orange, Is.GreaterThan(100), "The evidence curve must actually render inside the canvas, not only expose data to the control.");
        }
        finally { await window.DisposeAsync(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    [Test]
    public void HistoryReopenUsesSavedSnapshotsWithoutTheCurrentEditorDbcAndPassDetailsAreOptional()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false, mismatch: false);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var parent = new ProtocolTestWindow();
        try
        {
            parent.Show(); await parent.OpenResultsAsync(input.Saved.DirectoryPath);
            Assert.That(parent.Workspace.Database, Is.Null);
            var text = (RichTextBox)parent.FindName("EvidenceText");
            Assert.That(ProtocolResultPresentationTests.Text(text), Does.Not.Contain(ProtocolTestUi.Text("Test.Explanation.DetailTitle")));
            ((CheckBox)parent.FindName("PassedDetailsToggle")).IsChecked = true;
            Assert.That(ProtocolResultPresentationTests.Text(text), Does.Contain(ProtocolTestUi.Text("Test.Explanation.DetailTitle")));
            var review = await parent.OpenReviewAsync();
            Assert.That(review, Is.Not.Null);
            Assert.That(review!.Review, Is.Not.Null, review.StatusText);
            Assert.That(review.Review!.Locations.Any(location => location.FirstLine == 6), Is.True);
        }
        finally { await parent.DisposeForTestsAsync(); parent.Close(); }
    });

    [Test]
    public void FailedReloadClearsOldCurvesRatherThanShowingUnverifiedEvidence()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolEvidenceReviewWindow(input.Request());
        try
        {
            window.Show(); await window.LoadReviewAsync(); Assert.That(window.Chart.HasVisibleSeries, Is.True);
            await using (var edit = new FileStream(input.Saved.Summary.InputFiles[0].FilePath, FileMode.Open, FileAccess.Write)) edit.WriteByte((byte)'X');
            await window.LoadReviewAsync();
            Assert.That(window.Review, Is.Null);
            Assert.That(window.Chart.HasVisibleSeries, Is.False);
            Assert.That(window.RawGrid.Items, Is.Empty);
            Assert.That(window.StatusText, Does.Contain("REVIEW_FILE_HASH_MISMATCH"));
        }
        finally { await window.DisposeAsync(); }
    });

    [Test]
    public void FocusedOnlineSourceShowsTheVerifiedPhysicalAscLinesAndFramesTab()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(true);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolEvidenceReviewWindow(input.Request(), input.Assertion.TriggerSource);
        try
        {
            window.Show(); await window.LoadReviewAsync();
            var tabs = ((DockPanel)window.Content).Children.OfType<TabControl>().Single();
            Assert.That(tabs.SelectedIndex, Is.EqualTo(2));
            var sourceBody = (DockPanel)((TabItem)tabs.Items[2]).Content;
            var text = sourceBody.Children.OfType<TextBox>().Single();
            await ProtocolEvidenceReviewTests.Until(() => text.Text.Contains("> 6:", StringComparison.Ordinal));
            Assert.That(text.Text, Does.Contain("01 04"));
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m25-phase-4"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, 1320, 880, Path.Combine(output, "review-source-zh.png"));
            tabs.SelectedIndex = 1;
            ProtocolTestWindowTests.Render(window, 1320, 880, Path.Combine(output, "review-frames-zh.png"));
        }
        finally { await window.DisposeAsync(); }
    });

    [Test]
    public void CloseCancelsBackgroundVerificationAndReleasesOriginalFiles()
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new ProtocolEvidenceReviewWindow(input.Request()); window.Show();
        var loading = window.LoadReviewAsync(); await window.DisposeAsync(); await loading;
        Assert.That(window.IsVisible, Is.False);
        foreach (var file in input.Saved.Summary.InputFiles)
        { using var exclusive = new FileStream(file.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
    });
}
