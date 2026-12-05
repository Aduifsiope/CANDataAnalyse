using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionSuiteSettingsTests
{
    [Test]
    public void SuiteSettingsDefaultToTenPercentThreeIntervalsAndSurviveSaveReopen() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var root = Path.Combine(Path.GetTempPath(), "cadence-settings-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var window = new ProtocolTestWindow();
        try
        {
            Assert.That(window.FindName("InjectionSuiteSettingsButton"), Is.Null);
            var deviation = (TextBox)window.FindName("AvailabilityDeviationBox");
            var consecutive = (TextBox)window.FindName("AvailabilityConsecutiveBox");
            Assert.That(deviation.Text, Is.EqualTo("10")); Assert.That(consecutive.Text, Is.EqualTo("3"));
            deviation.Text = "20"; consecutive.Text = "2";
            var expected = new TestInjectionDataAvailability { AllowedPeriodDeviationPercent = 20, ConsecutiveExceededIntervals = 2 };
            Assert.That(window.Workspace.Document.Definition.InjectionSuite!.DataAvailability, Is.EqualTo(expected));
            Assert.That(window.Workspace.Document.IsDirty, Is.True);
            var path = Path.Combine(root, "cadence.cantest.json"); await window.SaveDocumentAsync(path); await window.OpenCaseFileAsync(path);
            Assert.That(window.Workspace.Document.Definition.InjectionSuite!.DataAvailability, Is.EqualTo(expected));
            Assert.That(TestCaseSerializer.Deserialize(await File.ReadAllBytesAsync(path)).InjectionSuite!.DataAvailability, Is.EqualTo(expected));
        }
        finally { await window.DisposeForTestsAsync(); window.Close(); Directory.Delete(root, true); }
    });

    [TestCase("-1", "3")]
    [TestCase("NaN", "3")]
    [TestCase("1e300", "3")]
    [TestCase("10", "0")]
    [TestCase("10", "1.5")]
    [TestCase("10", "2147483648")]
    public void InvalidSettingsCannotReplaceThePolicy(string percent, string count) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        var window = new BmsInjectionSuiteSettingsWindow(new());
        try
        {
            window.DeviationBox.Text = percent; window.ConsecutiveBox.Text = count;
            Assert.That(window.TryRead(out _), Is.False);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [TestCase(440, 270)]
    [TestCase(560, 300)]
    public void SettingsRemainCompactAndInsideTheWindow(int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new BmsInjectionSuiteSettingsWindow(new());
        try
        {
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-message-period"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(output, $"settings-{width}.png"));
            var root = (FrameworkElement)window.Content;
            foreach (var field in new[] { window.DeviationBox, window.ConsecutiveBox })
            {
                var bounds = field.TransformToAncestor(root).TransformBounds(new Rect(field.RenderSize));
                Assert.That(bounds.Right, Is.LessThanOrEqualTo(root.ActualWidth)); Assert.That(bounds.Bottom, Is.LessThanOrEqualTo(root.ActualHeight));
                Assert.That(field.ActualWidth, Is.LessThanOrEqualTo(150));
            }
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });
}
