using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using CanDataAnalyse.App.Charting;
using CanDataAnalyse.App.Controls;

namespace CanDataAnalyse.App.Tests.Workspace;

[Apartment(ApartmentState.STA)]
public sealed class MainWindowButtonIconTests
{
    [TestCase("MainWindow.xaml")]
    [TestCase("Charting/ChartWorkspaceControl.xaml")]
    public void TextCommandsUseTheSharedIconTemplate(string file)
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "code")))
            directory = directory.Parent;
        Assert.That(directory, Is.Not.Null);
        var document = XDocument.Load(Path.Combine(directory!.FullName, "code/src/CanDataAnalyse.App", file));
        XNamespace icons = "clr-namespace:CanDataAnalyse.App.Controls";
        foreach (var button in document.Descendants().Where(element => element.Name.LocalName == "Button" &&
                     ((string?)element.Attribute("Content"))?.StartsWith("{DynamicResource", StringComparison.Ordinal) == true))
        {
            Assert.That((string?)button.Attribute(icons + "ButtonIcon.Glyph"), Is.Not.Null.And.Not.Empty, button.ToString());
            Assert.That((string?)button.Attribute("ContentTemplate"), Is.EqualTo("{DynamicResource IconButtonContent}"));
        }
    }

    [TestCase(980, "zh-CN")]
    [TestCase(980, "en-US")]
    [TestCase(1440, "zh-CN")]
    [TestCase(1440, "en-US")]
    public void IconsRenderAndCommandsFitInLocalizedLayouts(int width, string language)
    {
        var application = Application.Current;
        if (application is null)
        {
            var app = new App();
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }
        var window = new MainWindow { Width = width, Height = 880, FontSize = 14, ShowActivated = false };
        window.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/CanDataAnalyse.App;component/Resources/IconButtons.xaml", UriKind.Relative)
        });
        window.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"/CanDataAnalyse.App;component/Resources/Localization/Strings.{language}.xaml", UriKind.Relative)
        });
        try
        {
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var root = (FrameworkElement)window.Content;
            var chart = (ChartWorkspaceControl)window.FindName("ChartWorkspace");
            var buttons = new[] { "OpenDbcButton", "OpenLogButton", "CsvTemplateButton", "GenerateChartButton",
                "CancelGenerationButton", "ExportPngButton", "ExportExcelButton", "OnlineCanButton", "OnlineChartButton",
                "MainSettingsButton", "LanguageButton", "ValidateCsvTemplateButton", "CancelCsvTemplateValidationButton",
                "ChangeCsvTemplateButton", "EditCsvTemplateButton", "CsvTemplateMatchDetailsButton", "ClearSignalSelectionButton" }
                .Select(name => (Button)window.FindName(name))
                .Concat(new[] { "FitXAxisButton", "FitYAxisButton", "ResetViewButton", "YAxisTickAlignmentButton" }
                    .Select(name => (Button)chart.FindName(name))).ToArray();
            var rectangles = new List<Rect>();
            Assert.That(new Typeface("Segoe MDL2 Assets").TryGetGlyphTypeface(out var font), Is.True);
            foreach (var button in buttons)
            {
                var glyph = ButtonIcon.GetGlyph(button);
                Assert.That(glyph, Has.Length.EqualTo(1), button.Name);
                Assert.That(font.CharacterToGlyphMap.ContainsKey(glyph[0]), Is.True, button.Name);
                Assert.That(button.ContentTemplate, Is.Not.Null, button.Name);
                Assert.That(button.ToolTip, Is.Not.Null, button.Name);
                if (!button.IsVisible || ToolBar.GetIsOverflowItem(button)) continue;
                var icon = Descendants(button).OfType<TextBlock>().SingleOrDefault(text => text.Text == glyph);
                Assert.That(icon, Is.Not.Null, $"{button.Name} did not render its icon.");
                Assert.That(icon!.ActualWidth, Is.GreaterThan(0));
                var bounds = new Rect(button.TranslatePoint(new Point(), root), button.RenderSize);
                Assert.That(bounds.Left, Is.GreaterThanOrEqualTo(-0.5), button.Name);
                Assert.That(bounds.Right, Is.LessThanOrEqualTo(root.ActualWidth + 0.5), button.Name);
                Assert.That(bounds.Bottom, Is.LessThanOrEqualTo(root.ActualHeight + 0.5), button.Name);
                Assert.That(rectangles.Any(previous => Rect.Intersect(previous, bounds) is var overlap &&
                    overlap.Width > 1 && overlap.Height > 1), Is.False, $"{button.Name} overlaps another command.");
                rectangles.Add(bounds);
                var label = Descendants(button).OfType<AccessText>().SingleOrDefault();
                if (label is not null)
                    Assert.That(label.ActualWidth, Is.GreaterThanOrEqualTo(label.DesiredSize.Width - 0.5), button.Name);
            }
            foreach (var name in new[] { "ExpandSignalPanelButton", "CollapseSignalPanelButton", "ClearSignalSearchButton" })
            {
                var button = (Button)window.FindName(name);
                Assert.That(button.ContentTemplate, Is.SameAs(window.FindResource("IconOnlyButtonContent")));
                Assert.That(button.ToolTip, Is.Not.Null);
            }
            var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight,
                96, 96, PixelFormats.Pbgra32);
            image.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"main-icons-{width}-{language}.png");
            using var stream = File.Create(path);
            encoder.Save(stream);
            TestContext.Progress.WriteLine(path);
        }
        finally
        {
            window.Close();
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
