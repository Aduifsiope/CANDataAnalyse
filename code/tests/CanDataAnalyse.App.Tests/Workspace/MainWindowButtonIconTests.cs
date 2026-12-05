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
using CanDataAnalyse.App.CsvTemplates;

namespace CanDataAnalyse.App.Tests.Workspace;

[Apartment(ApartmentState.STA)]
public sealed class MainWindowButtonIconTests
{
    [TestCase("Workspace/AnalysisWorkspaceControl.xaml", "CsvTemplateButton", "Workspace/AnalysisWorkspaceControl.xaml", "ExportExcelButton")]
    [TestCase("Workspace/AnalysisWorkspaceControl.xaml", "GenerateChartButton", "Workspace/AnalysisWorkspaceControl.xaml", "OnlineChartButton")]
    [TestCase("Charting/ChartWorkspaceControl.xaml", "FitXAxisButton", "Charting/ChartWorkspaceControl.xaml", "FitYAxisButton")]
    [TestCase("Workspace/AnalysisWorkspaceControl.xaml", "CancelGenerationButton", "Workspace/AnalysisWorkspaceControl.xaml", "StopFollowButton")]
    [TestCase("MainWindow.xaml", "ProtocolTestButton", "ProtocolTesting/InjectionTestWorkspaceControl.xaml", "ValidateCaseButton")]
    public void DifferentActionsHaveDistinctIcons(string firstFile, string firstName, string secondFile, string secondName)
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "code")))
            directory = directory.Parent;
        Assert.That(directory, Is.Not.Null);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace icons = "clr-namespace:CanDataAnalyse.App.Controls";
        string IconFor(string file, string name)
        {
            var document = XDocument.Load(Path.Combine(directory!.FullName, "code/src/CanDataAnalyse.App", file));
            var button = document.Descendants().Single(element => (string?)element.Attribute(x + "Name") == name);
            return (string?)button.Attribute(icons + "ButtonIcon.Glyph") ?? string.Empty;
        }
        var first = IconFor(firstFile, firstName);
        var second = IconFor(secondFile, secondName);
        Assert.That(first, Is.Not.Empty, firstName);
        Assert.That(second, Is.Not.Empty, secondName);
        Assert.That(first, Is.Not.EqualTo(second), $"{firstName} and {secondName} represent different actions.");
    }

    [Test]
    public void SharedIconTemplateUsesVectorShapes()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "code")))
            directory = directory.Parent;
        Assert.That(directory, Is.Not.Null);
        var document = XDocument.Load(Path.Combine(directory!.FullName, "code/src/CanDataAnalyse.App/Resources/IconButtons.xaml"));
        Assert.That(document.Descendants().Any(element => element.Name.LocalName == "Path"), Is.True,
            "Shared command icons should render as scalable vector paths.");
        Assert.That(document.Descendants().Attributes("FontFamily").Any(attribute => attribute.Value == "Segoe MDL2 Assets"), Is.False);
    }

    [Test]
    public void EveryCommandIconResolvesToAUsableFrozenGeometry()
    {
        var converter = new LucideGeometryConverter();
        var names = typeof(ButtonIcon).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!).Distinct(StringComparer.Ordinal);
        foreach (var name in names)
        {
            var icon = converter.Convert(name, typeof(Geometry), null!, System.Globalization.CultureInfo.InvariantCulture);
            Assert.That(icon, Is.InstanceOf<Geometry>(), name);
            var geometry = (Geometry)icon;
            Assert.That(geometry.IsEmpty(), Is.False, name);
            Assert.That(geometry.IsFrozen, Is.True, name);
        }
    }

    [TestCase(ButtonIcon.Table, ButtonIcon.ExportExcel)]
    [TestCase(ButtonIcon.Chart, ButtonIcon.LiveChart)]
    [TestCase(ButtonIcon.FitX, ButtonIcon.FitY)]
    [TestCase(ButtonIcon.Cancel, ButtonIcon.Stop)]
    [TestCase(ButtonIcon.ProtocolTest, ButtonIcon.Validate)]
    public void DistinctActionsHaveDifferentVectorShapes(string first, string second)
    {
        var converter = new LucideGeometryConverter();
        var firstShape = (Geometry)converter.Convert(first, typeof(Geometry), null!, System.Globalization.CultureInfo.InvariantCulture);
        var secondShape = (Geometry)converter.Convert(second, typeof(Geometry), null!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.That(firstShape.GetFlattenedPathGeometry().ToString(System.Globalization.CultureInfo.InvariantCulture),
            Is.Not.EqualTo(secondShape.GetFlattenedPathGeometry().ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    [TestCase("MainWindow.xaml")]
    [TestCase("Workspace/AnalysisWorkspaceControl.xaml")]
    [TestCase("Charting/ChartWorkspaceControl.xaml")]
    [TestCase("Exporting/ExcelExportWindow.xaml")]
    [TestCase("Exporting/PngExportWindow.xaml")]
    [TestCase("CsvTemplates/CsvTemplateEditorWindow.xaml")]
    [TestCase("CsvTemplates/CsvTemplateSelectionWindow.xaml")]
    [TestCase("CsvTemplates/CsvTemplateCandidateSelectionWindow.xaml")]
    [TestCase("CsvTemplates/CsvTemplateFileNameWindow.xaml")]
    [TestCase("CsvTemplates/CsvTemplateMatchDetailsWindow.xaml")]
    [TestCase("CsvTemplates/CsvTimestampFormatHelpWindow.xaml")]
    [TestCase("Online/OnlineAscRecordingSettingsWindow.xaml")]
    [TestCase("Online/OnlineHistorySettingsWindow.xaml")]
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
            var buttons = new[] { "OpenDbcButton", "OpenLogButton", "CsvTemplateButton", "ProtocolTestButton", "GenerateChartButton",
                "CancelGenerationButton", "ExportPngButton", "ExportExcelButton", "OnlineCanButton", "OnlineChartButton",
                "MainSettingsButton", "LanguageButton", "ValidateCsvTemplateButton", "CancelCsvTemplateValidationButton",
                "ChangeCsvTemplateButton", "EditCsvTemplateButton", "CsvTemplateMatchDetailsButton", "ClearSignalSelectionButton" }
                .Select(name => (Button)window.FindName(name))
                .Concat(new[] { "FitXAxisButton", "FitYAxisButton", "ResetViewButton", "YAxisTickAlignmentButton" }
                    .Select(name => (Button)chart.FindName(name))).ToArray();
            var rectangles = new List<Rect>();
            foreach (var button in buttons)
            {
                var glyph = ButtonIcon.GetGlyph(button);
                Assert.That(glyph, Is.Not.Empty, button.Name);
                Assert.That(button.ContentTemplate, Is.Not.Null, button.Name);
                Assert.That(button.ToolTip, Is.Not.Null, button.Name);
                if (!button.IsVisible || ToolBar.GetIsOverflowItem(button)) continue;
                var icon = Descendants(button).OfType<System.Windows.Shapes.Path>()
                    .SingleOrDefault(path => path.Data is not null && !path.Data.IsEmpty() && path.Stroke is not null);
                Assert.That(icon, Is.Not.Null, $"{button.Name} did not render its icon.");
                Assert.That(icon!.Stroke.ToString(), Is.EqualTo(button.Foreground.ToString()), button.Name);
                Assert.That(icon.IsEnabled, Is.EqualTo(button.IsEnabled), button.Name);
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
                Assert.That(System.Windows.Automation.AutomationProperties.GetName(button), Is.EqualTo(button.ToolTip?.ToString()), name);
            }
            var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight,
                96, 96, PixelFormats.Pbgra32);
            image.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            var outputDirectory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "outputs", "icon-redesign", "screenshots");
            Directory.CreateDirectory(outputDirectory);
            var path = Path.Combine(outputDirectory, $"main-icons-{width}-{language}-{Guid.NewGuid():N}.png");
            using var stream = File.Create(path);
            encoder.Save(stream);
            TestContext.Progress.WriteLine(path);
        }
        finally
        {
            window.Close();
        }
    }

    [TestCase(1050, "zh-CN")]
    [TestCase(1050, "en-US")]
    [TestCase(1280, "zh-CN")]
    [TestCase(1280, "en-US")]
    public void CsvEditorCommandsRenderWithoutClipping(int width, string language)
    {
        if (Application.Current is null)
        {
            var app = new App(); app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }
        var window = new CsvTemplateEditorWindow { Width = width, Height = 800, ShowActivated = false };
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
            var buttons = Descendants(root).OfType<Button>()
                .Where(button => button.IsVisible && !string.IsNullOrEmpty(ButtonIcon.GetGlyph(button))).ToArray();
            Assert.That(buttons.Length, Is.GreaterThanOrEqualTo(7));
            foreach (var button in buttons)
            {
                var icon = Descendants(button).OfType<System.Windows.Shapes.Path>()
                    .SingleOrDefault(path => path.Data is not null && !path.Data.IsEmpty() && path.Stroke is not null);
                Assert.That(icon, Is.Not.Null, button.Content?.ToString());
                Assert.That(icon!.Stroke.ToString(), Is.EqualTo(button.Foreground.ToString()));
                var label = Descendants(button).OfType<AccessText>().SingleOrDefault();
                if (label is not null)
                    Assert.That(label.ActualWidth, Is.GreaterThanOrEqualTo(label.DesiredSize.Width - 0.5), button.Content?.ToString());
                var bounds = new Rect(button.TranslatePoint(new Point(), root), button.RenderSize);
                Assert.That(bounds.Right, Is.LessThanOrEqualTo(root.ActualWidth + 0.5), button.Content?.ToString());
            }
            if (language == "en-US")
            {
                var labels = Descendants(root).OfType<TextBlock>().ToArray();
                var title = labels.Single(label => label.Text == (string)window.FindResource("CsvEditor.ColumnMapping"));
                var hint = labels.Single(label => label.Text == (string)window.FindResource("CsvEditor.OptionalColumnsHint"));
                var titleBounds = new Rect(title.TranslatePoint(new Point(), root), title.RenderSize);
                var hintBounds = new Rect(hint.TranslatePoint(new Point(), root), hint.RenderSize);
                var overlap = Rect.Intersect(titleBounds, hintBounds);
                Assert.That(overlap.IsEmpty || overlap.Width <= 0.5 || overlap.Height <= 0.5, Is.True,
                    "The column mapping heading must not overlap its hint.");
                foreach (var key in new[] { "CsvEditor.FrameFormat", "CsvEditor.FrameKind" })
                {
                    var label = labels.Single(item => item.Text == (string)window.FindResource(key));
                    Assert.That(label.TextWrapping, Is.EqualTo(TextWrapping.Wrap), key);
                }
            }
            var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(window);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            var outputDirectory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "outputs", "icon-redesign", "screenshots");
            Directory.CreateDirectory(outputDirectory);
            var path = Path.Combine(outputDirectory, $"csv-icons-{width}-{language}-{Guid.NewGuid():N}.png");
            using var stream = File.Create(path); encoder.Save(stream); TestContext.Progress.WriteLine(path);
        }
        finally { window.Close(); }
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
