using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolValidityLayoutTests
{
    [TestCase(false, true)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(true, false)]
    public void AutomaticValidityIsGroupedUnderItsSelectorAndManualEditingStillWorks(bool english, bool dbcCycle) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "validity-layout-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var dbc = Path.Combine(root, "cycle.dbc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 Status: 8 ECU\n SG_ Value : 0|8@1+ (1,0) [0|255] \"\" ECU\n" +
            (dbcCycle ? "BA_DEF_ BO_ \"GenMsgCycleTime\" INT 0 65535;\nBA_ \"GenMsgCycleTime\" BO_ 256 500;\n" : ""));
        ProtocolTestWindowTests.LoadStylesAndLanguage(english);
        await using var model = new ProtocolTestWorkspaceModel(document: new(revisions: new(Path.Combine(root, "drafts"))));
        Window? window = null;
        try
        {
            Assert.That(await model.LoadDbcAsync(dbc), Is.True);
            var reference = model.Signals.Single().Reference;
            var editor = new ProtocolRuleEditor(new() { Name = "Layout", Trigger = new() { Signal = reference }, Target = new() { Signal = reference } }, model.Signals, []);
            window = new() { Content = new ScrollViewer { Content = editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Width = 1000, Height = 900 };
            window.Show(); await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.That(Visuals<TextBlock>(editor).Any(t => t.Text == (english ? "Debounce Time (ms)" : "消除抖动时间（ms）")), Is.True);
            var trigger = editor.TriggerEditor;
            var source = Visuals<TextBlock>(trigger).Single(t => t.Text.StartsWith(dbcCycle ? "500 ms" : "100 ms", StringComparison.Ordinal));
            var sourceTop = source.TransformToAncestor(trigger).Transform(new Point());
            var boxBottom = trigger.ValidityBox.TransformToAncestor(trigger).Transform(new Point(0, trigger.ValidityBox.ActualHeight));
            Assert.That(sourceTop.Y - boxBottom.Y, Is.InRange(0, 6), "Automatic validity must sit directly below its selector.");
            Assert.That(sourceTop.X, Is.EqualTo(boxBottom.X).Within(1));
            Assert.That(trigger.ValidityValueBox.IsVisible, Is.False, "No empty manual row should separate automatic mode and its resolved value.");
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m24-phase-20"); Directory.CreateDirectory(output);
            ProtocolTestWindowTests.Render(window, 1000, 900, Path.Combine(output, $"validity-{(english ? "en" : "zh")}-{(dbcCycle ? "dbc" : "fallback")}.png"));
            trigger.ValidityBox.SelectedValue = TestDataValidityMode.Manual; window.UpdateLayout();
            Assert.That(trigger.ValidityValueBox.IsVisible, Is.True); Assert.That(source.IsVisible, Is.False);
            trigger.ValueEditor.NumberBox.Text = "1"; trigger.ValidityValueBox.Text = "237";
            Assert.That(trigger.TryRead(out var manual), Is.True); Assert.That(manual.DataValidity.ManualMilliseconds, Is.EqualTo(237));
            trigger.ValidityBox.SelectedValue = TestDataValidityMode.Automatic; window.UpdateLayout();
            Assert.That(source.IsVisible, Is.True); Assert.That(trigger.ValidityValueBox.IsVisible, Is.False);
            Assert.That(trigger.TryRead(out var automatic), Is.True); Assert.That(automatic.DataValidity.Mode, Is.EqualTo(TestDataValidityMode.Automatic));
            Assert.That(automatic.DataValidity.ManualMilliseconds, Is.Null);
            trigger.ValidityBox.SelectedValue = TestDataValidityMode.Manual; window.UpdateLayout();
            Assert.That(trigger.ValidityValueBox.Text, Is.EqualTo("237"));
        }
        finally { window?.Close(); Directory.Delete(root, true); }
    });

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Visuals<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
}
