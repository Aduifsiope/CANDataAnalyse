using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolM25LayoutRegressionTests
{
    [TestCase(true, 980, 650)]
    [TestCase(false, 980, 650)]
    [TestCase(true, 1420, 900)]
    [TestCase(false, 1420, 900)]
    public void RealWindowKeepsTwoRowsEvidenceAndCommandsVisible(bool english, int width, int height)
        => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var root = Path.Combine(Path.GetTempPath(), "m25-layout-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "input.dbc"); var log = Path.Combine(root, "input.asc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Control: 2 ECU\n SG_ A : 0|8@1+ (1,0) [0|1] \"\" ECU\n SG_ B : 8|8@1+ (1,0) [0|1] \"\" ECU\n");
        await File.WriteAllTextAsync(log, "base hex timestamps absolute\n0 1 100 Rx d 2 00 00\n0.01 1 100 Rx d 2 01 01\n0.02 1 100 Rx d 2 00 01\n0.03 1 100 Rx d 2 01 00\n");
        var window = new ProtocolTestWindow { Width = width, Height = height };
        try
        {
            window.SetDefinition(new() { Name = "Window layout", Dbc = new("input.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
                Rules = [new() { Name = "Independent triggers", Trigger = new() { Signal = new(256, CanFrameFormat.Standard, null, "Control", "A", ""), Value = TestOperand.Numeric(1) },
                    Target = new() { Signal = new(256, CanFrameFormat.Standard, null, "Control", "B", ""), Value = TestOperand.Numeric(1) } }] });
            await window.LoadDbcAsync(dbc); window.SetInput(log); window.Show();
            await window.SaveDocumentAsync(Path.Combine(root, "case.cantest.json"));
            await window.RunTestsAsync(Path.Combine(root, "results"));
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var content = (FrameworkElement)window.Content;
            var grid = (DataGrid)window.FindName("InstanceGrid");
            var evidence = (RichTextBox)window.FindName("EvidenceText");
            var second = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(1);
            Assert.That(second, Is.Not.Null);
            var scrollbar = Descendants(grid).OfType<ScrollBar>().First(bar => bar.Orientation == Orientation.Horizontal);
            var secondBottom = second.TranslatePoint(new(0, second.ActualHeight), grid).Y;
            Assert.That(secondBottom, Is.LessThanOrEqualTo(grid.ActualHeight - scrollbar.ActualHeight - 1),
                "The whole second result must be above the horizontal scrollbar without scrolling.");
            Assert.That(evidence.ActualHeight, Is.GreaterThanOrEqualTo(170), "The real client area must expose evidence body text, not only headings.");
            foreach (var name in new[] { "NewCaseButton", "OpenCaseButton", "SaveCaseButton", "CaseSettingsButton", "VersionsButton", "ProtocolHelpButton", "PreviousPageButton", "NextPageButton" })
            {
                var button = (Button)window.FindName(name);
                Assert.That(button.ToolTip, Is.Not.Null.And.Not.Empty);
                Assert.That(AutomationProperties.GetName(button), Is.Not.Empty);
                Assert.That(Descendants(button).OfType<Border>().Any(border => border.Name == "Chrome" && border.CornerRadius.TopLeft == 5), Is.True,
                    "Compact commands must retain the shared button appearance.");
            }
            foreach (var name in new[] { "ExportReportsButton", "ReviewEvidenceButton", "SourceBox", "ViewSourceButton", "PassedDetailsToggle" })
            {
                var control = (FrameworkElement)window.FindName(name);
                var bounds = new Rect(control.TranslatePoint(new(), content), new Size(control.ActualWidth, control.ActualHeight));
                Assert.That(bounds.Right, Is.LessThanOrEqualTo(content.ActualWidth));
                Assert.That(bounds.Bottom, Is.LessThanOrEqualTo(content.ActualHeight));
            }
            ((CheckBox)window.FindName("PassedDetailsToggle")).IsChecked = true;
            grid.SelectedIndex = 1; window.UpdateLayout();
            Assert.That(evidence.ActualHeight, Is.GreaterThanOrEqualTo(170));
            TestContext.WriteLine($"{(english ? "en" : "zh")} {width}x{height}: result/evidence height {evidence.ActualHeight:F1} DIP; second row bottom {secondBottom:F1} DIP.");
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m25-review-1"); Directory.CreateDirectory(output);
            var size = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(new Point(), size));
            bitmap.Render(background);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(output, $"real-window-{(english ? "en" : "zh")}-{width}.png")); encoder.Save(file);
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); Directory.Delete(root, true); }
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
