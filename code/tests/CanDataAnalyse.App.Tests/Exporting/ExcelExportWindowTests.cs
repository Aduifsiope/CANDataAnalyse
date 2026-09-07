using System.Reflection;
using System.Threading;
using System.Windows.Controls;
using CanDataAnalyse.App.Exporting;

namespace CanDataAnalyse.App.Tests.Exporting;

[Apartment(ApartmentState.STA)]
public sealed class ExcelExportWindowTests
{
    [Test]
    public void WindowDefaultsToExistingSampleTimelineMode()
    {
        var window = new ExcelExportWindow();

        Assert.Multiple(() =>
        {
            Assert.That(window.Icon, Is.Not.Null);
            Assert.That(
                GetField<RadioButton>(window, "SampleTimelineOption").IsChecked,
                Is.True);
            Assert.That(
                CreateSelectedOptions(window),
                Is.EqualTo(ExcelExportOptions.Default));
        });
    }

    [Test]
    public void WindowCanSelectPerSecondSummaryMode()
    {
        var window = new ExcelExportWindow();
        GetField<RadioButton>(window, "SampleTimelineOption").IsChecked = false;
        GetField<RadioButton>(window, "PerSecondSummaryOption").IsChecked = true;

        Assert.That(
            CreateSelectedOptions(window),
            Is.EqualTo(ExcelExportOptions.PerSecondSummary));
    }

    private static ExcelExportOptions CreateSelectedOptions(
        ExcelExportWindow window) =>
        (ExcelExportOptions)typeof(ExcelExportWindow)
            .GetMethod(
                "CreateSelectedOptions",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null)!;

    private static T GetField<T>(ExcelExportWindow window, string name)
        where T : class =>
        (T)typeof(ExcelExportWindow)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;
}
