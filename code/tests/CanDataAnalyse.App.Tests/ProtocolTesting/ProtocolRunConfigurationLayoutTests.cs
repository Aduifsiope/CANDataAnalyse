using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolRunConfigurationLayoutTests
{
    [TestCase(false, 640, 550)]
    [TestCase(true, 640, 550)]
    [TestCase(false, 520, 400)]
    [TestCase(true, 520, 400)]
    public void OverrideCheckboxAndEditorShareAlignedRightHandColumns(bool english, int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        var definition = new TestCaseDefinition { Parameters =
        [
            new() { Name = "MinimumVoltage", Unit = "V", DefaultValue = TestOperand.Numeric(60), Minimum = 0, Maximum = 100 },
            new() { Name = "ResponseMs", Type = TestParameterType.Duration, Unit = "ms", DefaultValue = TestOperand.Numeric(50), Minimum = 0, Maximum = 500 },
            new() { Name = "ExpectedMos", Type = TestParameterType.DbcEnum, DefaultValue = TestOperand.Enum(1, "Enabled") },
            new() { Name = "CustomerDefinedLongParameterNameForVoltageThreshold", Unit = "V", DefaultValue = TestOperand.Numeric(59.9), Minimum = 0, Maximum = 100 }
        ] };
        var window = new ProtocolRunConfigurationWindow(definition, [], Path.GetTempPath(), new([]), new string('a', 64)) { Width = width, Height = height };
        try
        {
            window.Show(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            double? valueLeft = null; double? checkLeft = null;
            foreach (var parameter in definition.Parameters)
            {
                var (check, editor) = window.ParameterControl(parameter.Name);
                editor.BringIntoView(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var checkBounds = Bounds(check, window); var editorBounds = Bounds(editor, window);
                Assert.That(checkBounds.Left, Is.GreaterThan(window.ActualWidth / 2), "Override checkbox belongs to the right-hand control group.");
                Assert.That(editorBounds.Left, Is.GreaterThanOrEqualTo(checkBounds.Right + 8));
                Assert.That(editorBounds.Right, Is.LessThan(window.ActualWidth - 16));
                Assert.That(checkBounds.Top + checkBounds.Height / 2, Is.EqualTo(editorBounds.Top + editorBounds.Height / 2).Within(1));
                if (valueLeft is not null) Assert.That(editorBounds.Left, Is.EqualTo(valueLeft.Value).Within(.5));
                if (checkLeft is not null) Assert.That(checkBounds.Left, Is.EqualTo(checkLeft.Value).Within(.5));
                valueLeft = editorBounds.Left; checkLeft = checkBounds.Left;
                var row = (Grid)editor.Parent; var labels = row.Children.OfType<StackPanel>().Single();
                Assert.That(Bounds(labels, window).Right, Is.LessThanOrEqualTo(checkBounds.Left - 8));
                Assert.That(labels.Children.OfType<TextBlock>().First().Text, Does.Contain(parameter.Name));
                Assert.That(AutomationProperties.GetName(check), Does.Contain(parameter.Name));
                Assert.That(check.IsChecked, Is.Not.True); Assert.That(editor.IsEnabled, Is.False);
                check.IsChecked = true; Assert.That(editor.IsEnabled, Is.True);
                Assert.That(editor.TryRead(out var operand), Is.True); Assert.That(operand, Is.EqualTo(parameter.DefaultValue));
                check.IsChecked = false; Assert.That(editor.IsEnabled, Is.False);
            }
            window.ParameterControl("MinimumVoltage").Editor.BringIntoView();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-run-configuration-layout"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, width, height, Path.Combine(output, $"configuration-{(english ? "en" : "zh")}-{width}.png"));
        }
        finally { window.Close(); LocalizationRuntime.ChangeLanguage(AppLanguage.SimplifiedChinese); }
    });

    private static Rect Bounds(FrameworkElement element, Window window) => new(element.TranslatePoint(new(0, 0), window), new Size(element.ActualWidth, element.ActualHeight));
}
