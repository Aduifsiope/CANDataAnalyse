using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.Exporting;

namespace CanDataAnalyse.App.Tests.Exporting;

[Apartment(ApartmentState.STA)]
public sealed class PngExportWindowTests
{
    [Test]
    public void WindowOffersOnlyCurrentSizeAndFullHd()
    {
        var window = new PngExportWindow(new Size(1280, 720));
        var radioButtons = Descendants<RadioButton>(window).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(window.Icon, Is.Not.Null);
            Assert.That(radioButtons, Has.Length.EqualTo(2));
            Assert.That(
                radioButtons.Select(button => button.Content?.ToString()),
                Is.EqualTo(new[]
                {
                    "当前尺寸（1280 × 720）",
                    "高清（1920 × 1080）"
                }));
        });
    }

    [Test]
    public void InvalidCurrentSizeDisablesCurrentOptionAndSelectsFullHd()
    {
        var window = new PngExportWindow(new Size(0, 720));
        var currentSize = GetField<RadioButton>(window, "CurrentSizeOption");
        var fullHd = GetField<RadioButton>(window, "FullHdOption");

        Assert.Multiple(() =>
        {
            Assert.That(currentSize.IsEnabled, Is.False);
            Assert.That(currentSize.IsChecked, Is.False);
            Assert.That(fullHd.IsChecked, Is.True);
            Assert.That(CreateSelectedOptions(window), Is.EqualTo(PngExportOptions.FullHd));
        });
    }

    [TestCase(true, 1280, 720)]
    [TestCase(false, 1920, 1080)]
    public void SelectedOptionCreatesExpectedDimensions(
        bool useCurrentSize,
        int expectedWidth,
        int expectedHeight)
    {
        var window = new PngExportWindow(new Size(1280, 720));
        GetField<RadioButton>(window, "CurrentSizeOption").IsChecked =
            useCurrentSize;
        GetField<RadioButton>(window, "FullHdOption").IsChecked =
            !useCurrentSize;

        Assert.That(
            CreateSelectedOptions(window),
            Is.EqualTo(new PngExportOptions(expectedWidth, expectedHeight)));
        Assert.That(window.SelectedOptions, Is.Null);
    }

    private static PngExportOptions CreateSelectedOptions(
        PngExportWindow window) =>
        (PngExportOptions)typeof(PngExportWindow)
            .GetMethod(
                "CreateSelectedOptions",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null)!;

    private static T GetField<T>(PngExportWindow window, string name)
        where T : class =>
        (T)typeof(PngExportWindow)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<object>())
        {
            if (child is T match)
            {
                yield return match;
            }

            if (child is not DependencyObject dependencyObject)
            {
                continue;
            }

            foreach (var descendant in Descendants<T>(dependencyObject))
            {
                yield return descendant;
            }
        }
    }
}
