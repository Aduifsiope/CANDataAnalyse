using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolSignalPickerTests
{
    [TestCase("0x311 ErrorCode")]
    [TestCase("785 ErrorCode")]
    [TestCase("bms_b errorcode")]
    public void SearchUsesTheFullMessageIdentityAndMultipleTerms(string search)
    {
        var signals = Signals(); var model = new ProtocolSignalPickerModel(signals, signals[0]);
        model.Filter(search, "", "");
        Assert.That(model.Messages, Has.Count.EqualTo(1));
        Assert.That(model.Candidate!.Reference.MessageId, Is.EqualTo(0x311));
        Assert.That(model.Candidate.Signal.Name, Is.EqualTo("BMS_ErrorCode"));
    }

    [Test]
    public void FiltersAndMessageSelectionNeverReturnHiddenCandidates()
    {
        var model = new ProtocolSignalPickerModel(Signals(), null);
        model.Filter("", "BMS_B", "枚举");
        Assert.That(model.Messages.SelectMany(message => message.Signals).All(signal => signal.Message.Transmitter == "BMS_B" && signal.IsEnum), Is.True);
        model.Filter("no_such_signal", "", "");
        Assert.That(model.Messages, Is.Empty); Assert.That(model.Candidate, Is.Null);
        model.Filter("ErrorCode", "", "数值");
        model.SelectMessage(model.Messages.Single(message => message.Message.Id == 0x311));
        Assert.That(model.Candidate!.Reference.MessageId, Is.EqualTo(0x311));
    }

    [Test]
    public void SameIdentifierAndSignalNameInDifferentFrameFormatsStayDistinct()
    {
        var signal = Signals()[0].Signal;
        var standard = Choice(new(0x301, CanFrameFormat.Standard, "Status", 8, "A", [signal]), signal);
        var extended = Choice(new(0x301, CanFrameFormat.Extended, "Status", 8, "B", [signal]), signal);
        var model = new ProtocolSignalPickerModel([standard, extended], extended);
        Assert.That(model.Messages, Has.Count.EqualTo(2)); Assert.That(model.Candidate, Is.SameAs(extended));
        model.SelectMessage(model.Messages.Single(message => message.Message.Format == CanFrameFormat.Standard));
        Assert.That(model.Candidate, Is.SameAs(standard));
    }

    [Test]
    public void FormAndPopupShowFormatAndProtocolForOtherwiseIdenticalSignals() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var signal = new CanSignalDefinition("Fault", 0, 8, SignalByteOrder.Intel, false, 1, 0, 0, 255, "", [], []);
        var summaries = new List<string>(); var tooltips = new List<string>(); var listLabels = new List<string>();
        foreach (var format in new[] { CanFrameFormat.Standard, CanFrameFormat.Extended })
        foreach (var protocol in new CanProtocolType?[] { null, CanProtocolType.ClassicCan, CanProtocolType.CanFd })
        {
            var message = new CanMessageDefinition(0x321, format, "Status", 8, "BMS", [signal],
                new(protocol, CanMessageProtocolRuleSource.VFrameFormatAssignment));
            var choice = Choice(message, signal);
            var selector = new ProtocolSignalSelector { ItemsSource = new[] { choice }, SelectedItem = choice };
            var picker = selector.CreatePicker();
            try
            {
                picker.Show(); picker.UpdateLayout();
                var expectedFormat = format == CanFrameFormat.Standard ? "标准帧" : "扩展帧";
                var expectedProtocol = protocol == CanProtocolType.ClassicCan ? "Classic CAN" : protocol == CanProtocolType.CanFd ? "CAN FD" : "Classic / FD 兼容";
                var summary = System.Windows.Automation.AutomationProperties.GetName(selector.OpenButton);
                var tooltip = selector.OpenButton.ToolTip.ToString()!;
                var candidate = ((TextBlock)picker.FindName("CandidateSummary")).Text;
                var messages = (ListBox)picker.FindName("MessageList");
                var container = (ListBoxItem)messages.ItemContainerGenerator.ContainerFromIndex(0);
                var label = string.Join(" ", VisualDescendants(container).OfType<TextBlock>().Select(text => text.Text));
                foreach (var text in new[] { summary, tooltip, candidate, label, ((TextBlock)picker.FindName("MessageSummary")).Text })
                {
                    Assert.That(text, Does.Contain(expectedFormat)); Assert.That(text, Does.Contain(expectedProtocol));
                }
                Assert.That(((TextBlock)picker.FindName("CandidateSummary")).ToolTip.ToString(), Is.EqualTo(candidate));
                Assert.That(selector.ToolTip.ToString(), Is.EqualTo(tooltip));
                summaries.Add(summary); tooltips.Add(tooltip); listLabels.Add(label);
                Assert.That(selector.SelectedItem, Is.SameAs(choice));
            }
            finally { picker.Close(); }
        }
        Assert.That(summaries.Distinct().Count(), Is.EqualTo(6)); Assert.That(tooltips.Distinct().Count(), Is.EqualTo(6));
        Assert.That(listLabels.Distinct().Count(), Is.EqualTo(6));
        return Task.CompletedTask;
    });

    [Test]
    public void MessageRowsHaveVisibleSeparatorsWhenSelectedAndUnselected() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var picker = new ProtocolSignalPickerWindow(Signals(), null);
        try
        {
            picker.Show(); picker.UpdateLayout();
            var list = (ListBox)picker.FindName("MessageList");
            foreach (var index in new[] { 0, 1 })
            {
                var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
                var divider = VisualDescendants(container).OfType<Border>().FirstOrDefault(border => border.Name == "MessageDivider");
                Assert.That(divider, Is.Not.Null);
                Assert.That(divider!.BorderThickness.Bottom, Is.GreaterThanOrEqualTo(1));
                Assert.That(divider.ActualWidth, Is.GreaterThan(180));
            }
        }
        finally { picker.Close(); }
        return Task.CompletedTask;
    });

    [Test]
    public void CancelPreservesTheReferenceAndUnfinishedConditionValues() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var signals = Signals(); var original = signals.First(signal => signal.Reference.MessageId == 0x301);
        var editor = new ProtocolConditionEditor(new() { Signal = original.Reference, Value = TestOperand.Numeric(17) }, signals, []);
        editor.ValueEditor.NumberBox.Text = "1e";
        var changes = 0; editor.Edited += (_, _) => changes++;
        var picker = editor.SignalBox.CreatePicker();
        picker.Loaded += (_, _) =>
        {
            ((TextBox)picker.FindName("SearchBox")).Text = "ErrorCode BMS_B";
            Assert.That(((Button)picker.FindName("ConfirmButton")).IsEnabled, Is.True);
            Assert.That(editor.SignalBox.SelectedItem, Is.SameAs(original));
            picker.Close();
        };
        Assert.That(picker.ShowDialog(), Is.False); editor.SignalBox.ApplySelection(picker);
        Assert.That(picker.SelectedSignal, Is.Null); Assert.That(changes, Is.Zero);
        Assert.That(editor.SignalBox.SelectedItem, Is.SameAs(original)); Assert.That(editor.ValueEditor.NumberBox.Text, Is.EqualTo("1e"));
        return Task.CompletedTask;
    });

    [Test]
    public void ConfirmCommitsExactlyOnceAndUpdatesEnumOperandsAndAutomaticValidity() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var signals = Signals(); var editor = new ProtocolConditionEditor(new() { Signal = signals[0].Reference }, signals, []);
        var changes = 0; editor.Edited += (_, _) => changes++;
        var picker = editor.SignalBox.CreatePicker();
        picker.Loaded += (_, _) => { ((TextBox)picker.FindName("SearchBox")).Text = "0x201 ChargeMosStatus"; picker.ConfirmSelection(); };
        Assert.That(picker.ShowDialog(), Is.True); editor.SignalBox.ApplySelection(picker);
        Assert.That(changes, Is.EqualTo(1));
        Assert.That(editor.SignalBox.SelectedItem, Is.SameAs(picker.SelectedSignal));
        Assert.That(editor.ValueEditor.EnumBox.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(picker.SelectedSignal!.Signal.ValueDescriptions, Has.Count.EqualTo(2));
        Assert.That(picker.SelectedSignal.Message.CycleTime!.Milliseconds, Is.EqualTo(100));
        return Task.CompletedTask;
    });

    [Test]
    public void ActualSelectorButtonOpensAnOwnedDialogAndReturnsToItsWindow() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var signals = Signals();
        var editor = new ProtocolConditionEditor(new() { Signal = signals[0].Reference }, signals, []);
        var owner = new Window { Content = editor, Width = 950, Height = 650 };
        try
        {
            owner.Show();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var picker = Application.Current.Windows.OfType<ProtocolSignalPickerWindow>().Single();
                Assert.That(picker.Owner, Is.SameAs(owner));
                ((TextBox)picker.FindName("SearchBox")).Text = "0x311 ErrorCode";
                picker.ConfirmSelection();
            }));
            editor.SignalBox.OpenButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.That(((ProtocolSignalChoice)editor.SignalBox.SelectedItem!).Reference.MessageId, Is.EqualTo(0x311));
            Assert.That(owner.IsVisible, Is.True); Assert.That(owner.WindowState, Is.Not.EqualTo(WindowState.Minimized));
        }
        finally { owner.Close(); }
        return Task.CompletedTask;
    });

    [Test]
    public void EmptyAndUnresolvedReferencesCannotBeSilentlyReplaced() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var unresolved = new TestSignalReference(0x777, CanFrameFormat.Standard, null, "Removed", "Missing", "");
        var editor = new ProtocolConditionEditor(new() { Signal = unresolved }, [], []);
        Assert.That(editor.SignalBox.SelectedItem, Is.TypeOf<ProtocolUnresolvedSignal>());
        var picker = editor.SignalBox.CreatePicker();
        Assert.That(((Button)picker.FindName("ConfirmButton")).IsEnabled, Is.False);
        Assert.That(((ListBox)picker.FindName("MessageList")).Items, Is.Empty);
        editor.SignalBox.ApplySelection(picker);
        Assert.That(((ProtocolUnresolvedSignal)editor.SignalBox.SelectedItem!).Reference, Is.EqualTo(unresolved)); picker.Close();
        return Task.CompletedTask;
    });

    [Test]
    public void EnumParameterPickerExcludesNumericSignals() => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var editor = new ProtocolParameterEditor(new() { Type = TestParameterType.DbcEnum }, Signals());
        var picker = editor.EnumSignalBox.CreatePicker();
        var messages = ((ListBox)picker.FindName("MessageList")).Items.Cast<ProtocolSignalPickerMessage>();
        Assert.That(messages.SelectMany(message => message.Signals).All(signal => signal.IsEnum), Is.True);
        ((TextBox)picker.FindName("SearchBox")).Text = "PackVoltage";
        Assert.That(((Button)picker.FindName("ConfirmButton")).IsEnabled, Is.False); picker.Close();
        return Task.CompletedTask;
    });

    [TestCase(980, 650)]
    [TestCase(1180, 740)]
    public void SchemeAHasThreeUsablePanesAndVisibleCommands(int width, int height) => ProtocolTestWindowTests.RunOnDispatcher(() =>
    {
        ProtocolTestWindowTests.LoadStylesAndLanguage(false);
        var signals = Signals(); var picker = new ProtocolSignalPickerWindow(signals, signals.First(signal => signal.Reference.MessageId == 0x301))
        { Width = width, Height = height };
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-signal-picker-wpf"); Directory.CreateDirectory(output);
        try
        {
            picker.Show();
            ProtocolTestWindowTests.Render(picker, width, height, Path.Combine(output, $"picker-{width}.png"));
            var messages = (ListBox)picker.FindName("MessageList"); var list = (ListBox)picker.FindName("SignalList");
            var details = (StackPanel)picker.FindName("DetailPanel"); var confirm = (Button)picker.FindName("ConfirmButton");
            Assert.That(messages.ActualWidth, Is.GreaterThanOrEqualTo(210)); Assert.That(list.ActualWidth, Is.GreaterThanOrEqualTo(250));
            Assert.That(details.ActualWidth, Is.GreaterThanOrEqualTo(200)); Assert.That(list.ActualHeight, Is.GreaterThan(300));
            var bottom = confirm.TranslatePoint(new Point(confirm.ActualWidth, confirm.ActualHeight), (UIElement)picker.Content);
            Assert.That(bottom.X, Is.LessThanOrEqualTo(width)); Assert.That(bottom.Y, Is.LessThanOrEqualTo(height));
            Assert.That(details.Children.OfType<Grid>().Single().Children.OfType<TextBlock>().Select(text => text.Text), Does.Contain("200 ms"));
        }
        finally { picker.Close(); }
        return Task.CompletedTask;
    });

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in VisualDescendants(System.Windows.Media.VisualTreeHelper.GetChild(root, index))) yield return child;
    }

    private static ProtocolSignalChoice[] Signals()
    {
        var path = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "assets", "protocol-tests", "greenway-m24", "Greenway_Matrix_Protocol.dbc");
        return new CustomDbcParser().ParseFile(path).Database.Messages.SelectMany(message => message.Signals.Select(signal => Choice(message, signal))).ToArray();
    }
    private static ProtocolSignalChoice Choice(CanMessageDefinition message, CanSignalDefinition signal) =>
        new(new(message.Id, message.Format, message.ProtocolRule.RequiredProtocol, message.Name, signal.Name, signal.Unit), message, signal);
}
