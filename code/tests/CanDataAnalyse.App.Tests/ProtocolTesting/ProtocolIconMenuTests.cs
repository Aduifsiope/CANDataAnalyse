using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolIconMenuTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void VersionMenuRendersDistinctVectorIconsInBothLanguages(bool english) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var previous = LocalizationRuntime.IsInitialized ? LocalizationRuntime.Current : null;
        var previousLanguage = previous?.CurrentLanguage ?? AppLanguage.SimplifiedChinese;
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var window = new ProtocolTestWindow { ShowActivated = false };
        try
        {
            window.Show();
            var button = (Button)window.FindName("VersionsButton");
            var menu = button.ContextMenu;
            menu.PlacementTarget = button;
            menu.IsOpen = true;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var items = menu.Items.OfType<MenuItem>().ToArray();
            Assert.That(items, Has.Length.EqualTo(4));
            var names = new List<string>();
            foreach (var item in items)
            {
                var icon = (ContentControl)item.Icon;
                names.Add((string)icon.Content);
                var path = Descendants(icon).OfType<System.Windows.Shapes.Path>()
                    .SingleOrDefault(value => value.Data is not null && !value.Data.IsEmpty() && value.Stroke is not null);
                Assert.That(path, Is.Not.Null, item.Header?.ToString());
                Assert.That(path!.Stroke.ToString(), Is.EqualTo(item.Foreground.ToString()), item.Header?.ToString());
            }
            Assert.That(names.Distinct().Count(), Is.EqualTo(4));
            var bitmap = new RenderTargetBitmap((int)menu.ActualWidth, (int)menu.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(menu);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "outputs", "icon-redesign", "screenshots");
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, $"protocol-menu-{english}-{Guid.NewGuid():N}.png");
            using var stream = File.Create(file); encoder.Save(stream); TestContext.Progress.WriteLine(file);
            menu.IsOpen = false;
        }
        finally
        {
            await window.DisposeForTestsAsync(); window.Close();
            LocalizationRuntime.ChangeLanguage(previousLanguage);
            if (previous is not null) LocalizationRuntime.Initialize(previous);
        }
    });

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
