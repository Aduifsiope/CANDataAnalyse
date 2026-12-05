using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class InjectionToolbarLayoutTests
{
    [TestCase(980)]
    [TestCase(1440)]
    public void RunButtonAlignsWithItsToolbarNeighbors(int width) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var control = new InjectionTestWorkspaceControl(new ProtocolTestWorkspaceModel());
        var window = new Window { Content = control, Width = width, Height = 650 };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var buttons = new[] { "ProtocolHelpButton", "RunCaseButton", "StopCaseButton", "CancelInjectionButton" }
                .Select(name => (Button)control.FindName(name)).ToArray();
            var toolbar = (FrameworkElement)buttons[0].Parent;
            var origin = buttons.Select(button => button.TranslatePoint(new Point(), toolbar)).ToArray();
            var iconY = buttons.Select(button =>
            {
                var icon = Descendants(button).OfType<Viewbox>().Single();
                return icon.TranslatePoint(new Point(0, icon.ActualHeight / 2), toolbar).Y;
            }).ToArray();
            for (var i = 1; i < buttons.Length; i++)
            {
                Assert.That(buttons[i].ActualHeight, Is.EqualTo(buttons[0].ActualHeight).Within(.5), buttons[i].Name);
                Assert.That(iconY[i], Is.EqualTo(iconY[0]).Within(.5), buttons[i].Name);
                Assert.That(origin[i].X - origin[i - 1].X - buttons[i - 1].ActualWidth, Is.EqualTo(6).Within(.5), buttons[i].Name);
            }
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "injection-toolbar-alignment");
            Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, width, 650, Path.Combine(output, $"toolbar-{width}.png"));
        }
        finally { await control.DisposeAsync(); window.Close(); }
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
