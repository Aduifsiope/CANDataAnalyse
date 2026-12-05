using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Tests.ProtocolTesting;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Tests.CsvTemplates;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class CsvDataPrefixEditorTests
{
    private static T Control<T>(Window window, string name) where T : FrameworkElement => (T)window.FindName(name);
    private static CsvTemplate Read(CsvTemplateEditorWindow window) => (CsvTemplate)typeof(CsvTemplateEditorWindow)
        .GetMethod("CreateTemplateFromEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!;

    [Test]
    public void PrefixCanBeEnabledSavedReopenedAndDisabledWithoutChangingOldTemplates() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var path = Path.Combine(Path.GetTempPath(), "csv-prefix-" + Guid.NewGuid().ToString("N") + ".cantemplate");
        var window = new CsvTemplateEditorWindow();
        try
        {
            var enabled = Control<CheckBox>(window, "DataPrefixCheckBox"); var value = Control<TextBox>(window, "DataPrefixTextBox");
            Assert.That(enabled.IsChecked, Is.False); Assert.That(value.IsEnabled, Is.False);
            Assert.That(Read(window).UseDataPrefix, Is.False);
            enabled.IsChecked = true; value.Text = "x|";
            Assert.That(value.IsEnabled, Is.True);
            var template = Read(window); Assert.That(template.UseDataPrefix, Is.True); Assert.That(template.DataPrefix, Is.EqualTo("x|"));
            var serializer = new CsvTemplateSerializer(); serializer.Save(path, template);
            var reopened = new CsvTemplateEditorWindow(initialTemplate: serializer.Load(path));
            try
            {
                Assert.That(Control<CheckBox>(reopened, "DataPrefixCheckBox").IsChecked, Is.True);
                Assert.That(Control<TextBox>(reopened, "DataPrefixTextBox").Text, Is.EqualTo("x|"));
                Control<CheckBox>(reopened, "DataPrefixCheckBox").IsChecked = false;
                Assert.That(Read(reopened).UseDataPrefix, Is.False); Assert.That(Read(reopened).DataPrefix, Is.Null);
            }
            finally { reopened.Close(); }
            typeof(CsvTemplateEditorWindow).GetMethod("NewTemplate_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [window, new RoutedEventArgs(Button.ClickEvent)]);
            Assert.That(enabled.IsChecked, Is.False); Assert.That(value.Text, Is.Empty);
        }
        finally { window.Close(); if (File.Exists(path)) File.Delete(path); }
        return Task.CompletedTask;
    });

    [Test]
    public void PrefixIsNotSavedForMultipleDataColumns() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false); var window = new CsvTemplateEditorWindow();
        try
        {
            Control<CheckBox>(window, "DataPrefixCheckBox").IsChecked = true;
            Control<TextBox>(window, "DataPrefixTextBox").Text = "x|";
            Control<RadioButton>(window, "MultipleDataFormatRadioButton").IsChecked = true;
            for (var i = 0; i < 8; i++) Control<TextBox>(window, $"Data{i}ColumnTextBox").Text = (20 + i).ToString();
            Assert.That(Control<StackPanel>(window, "SingleDataPrefixPanel").Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(Read(window).UseDataPrefix, Is.False); Assert.That(Read(window).DataPrefix, Is.Null);
            Control<RadioButton>(window, "SingleDataFormatRadioButton").IsChecked = true;
            Assert.That(Read(window).UseDataPrefix, Is.True); Assert.That(Read(window).DataPrefix, Is.EqualTo("x|"));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [TestCase(1050)]
    [TestCase(1440)]
    public void PrefixControlsFitTheSingleDataSection(int width) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var window = new CsvTemplateEditorWindow(initialTemplate: CsvTemplate.CreateCurrentSampleTemplate() with { UseDataPrefix = true, DataPrefix = "x|" });
        try
        {
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "csv-data-prefix"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, width, 800, Path.Combine(output, $"editor-{width}.png"));
            var panel = Control<StackPanel>(window, "SingleDataPrefixPanel"); panel.BringIntoView(); window.UpdateLayout();
            var value = Control<TextBox>(window, "DataPrefixTextBox");
            var bounds = value.TransformToAncestor(panel).TransformBounds(new Rect(value.RenderSize));
            Assert.That(bounds.Right, Is.LessThanOrEqualTo(panel.ActualWidth)); Assert.That(value.ActualWidth, Is.InRange(120, 240));
            ProtocolTestWindowTests.Render(window, width, 800, Path.Combine(output, $"editor-{width}.png"));
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });
}
