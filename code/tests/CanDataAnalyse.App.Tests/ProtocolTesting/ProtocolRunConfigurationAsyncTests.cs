using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class ProtocolRunConfigurationAsyncTests
{
    [Test]
    public void ConstructorDetachesCallerCollectionsWithoutChangingTheRealVerdict() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var input = await Input.CreateAsync();
        var original = TestCaseSnapshot.Detach(input.Definition);
        ((List<TestParameterDefinition>)input.Definition.Parameters)[0] = input.Definition.Parameters[0] with { DefaultValue = TestOperand.Numeric(999) };
        ((List<TestSignalCondition>)input.Definition.Rules[0].Preconditions)[0] = input.Definition.Rules[0].Preconditions[0] with { Value = TestOperand.Numeric(999) };
        ((List<TestRuleDefinition>)input.Definition.Rules)[0] = input.Definition.Rules[0] with { Target = new() };
        Assert.That(await input.Dialog.ValidateConfigurationAsync(), Is.True);
        await input.AssertStoredPassAsync(original);
    });

    [Test]
    public void PendingConfirmationFreezesControlsAndRejectsASecondConfirmation() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var input = await Input.CreateAsync();
        var context = new PausedContext(SynchronizationContext.Current!);
        var pending = context.Capture(input.Dialog.ValidateConfigurationAsync);
        try
        {
            Assert.That(pending.IsCompleted, Is.False); Assert.That(input.Dialog.IsValidating, Is.True);
            Assert.That(input.Dialog.OutputBox.IsEnabled, Is.False);
            Assert.That(input.Dialog.ParameterControl("expected").Enabled.IsEnabled, Is.False);
            Assert.That(await input.Dialog.ValidateConfigurationAsync(), Is.False);
            input.Dialog.ParameterControl("expected").Editor.NumberBox.Text = "999";
            input.Dialog.OutputBox.Text = string.Empty;
        }
        finally { context.Resume(); }
        Assert.That(await pending, Is.True);
        Assert.That(input.Dialog.IsValidating, Is.False); Assert.That(input.Dialog.OutputBox.IsEnabled, Is.True);
        Assert.That(input.Dialog.Overrides["expected"].Number, Is.EqualTo(13));
        Assert.That(Path.GetDirectoryName(input.Dialog.ResultDirectory), Is.EqualTo(Path.Combine(input.Root, "runs")));
        await input.AssertStoredPassAsync(input.Definition);
    });

    [Test]
    public void ClosingPendingConfirmationCancelsWithoutPublishingExecutableOptions() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var input = await Input.CreateAsync();
        var context = new PausedContext(SynchronizationContext.Current!);
        var pending = context.Capture(input.Dialog.ValidateConfigurationAsync);
        try { input.Dialog.Close(); Assert.That(input.Dialog.ResultDirectory, Is.Empty); Assert.That(input.Dialog.Overrides, Is.Empty); }
        finally { context.Resume(); }
        Assert.That(await pending, Is.False); Assert.That(input.Dialog.IsValidating, Is.False);
        Assert.That(await input.Dialog.ValidateConfigurationAsync(), Is.False);
        Assert.That(input.Dialog.ResultDirectory, Is.Empty); Assert.That(input.Dialog.Overrides, Is.Empty);
        Assert.That(Directory.Exists(Path.Combine(input.Root, "runs")), Is.False);
    });

    [Test]
    public void InvalidOutputAfterSuccessClearsOptionsAndCanBeCorrected() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var input = await Input.CreateAsync();
        Assert.That(await input.Dialog.ValidateConfigurationAsync(), Is.True);
        input.Dialog.OutputBox.Text = " ";
        Assert.That(await input.Dialog.ValidateConfigurationAsync(), Is.False);
        Assert.That(input.Dialog.ResultDirectory, Is.Empty); Assert.That(input.Dialog.Overrides, Is.Empty);
        Assert.That(input.Dialog.Issues.Single().Code, Is.EqualTo("OUTPUT_DIRECTORY_INVALID"));
        input.Dialog.OutputBox.Text = Path.Combine(input.Root, "runs");
        Assert.That(await input.Dialog.ValidateConfigurationAsync(), Is.True);
        Assert.That(input.Dialog.Issues, Is.Empty); await input.AssertStoredPassAsync(input.Definition);
    });

    [Test]
    public void ActualModalConfirmationKeepsOptionsAfterItsClosedEvent() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var input = await Input.CreateAsync();
        var start = ((DockPanel)input.Dialog.Content).Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.IsDefault);
        _ = input.Dialog.Dispatcher.BeginInvoke(() => start.RaiseEvent(new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)), DispatcherPriority.ApplicationIdle);
        Assert.That(input.Dialog.ShowDialog(), Is.True);
        Assert.That(input.Dialog.IsVisible, Is.False); Assert.That(input.Dialog.ResultDirectory, Is.Not.Empty);
        Assert.That(input.Dialog.Overrides["expected"].Number, Is.EqualTo(13));
        await input.AssertStoredPassAsync(input.Definition);
    });

    [Test]
    public void ValidationErrorFocusesTheInputAfterItHasBeenReenabled() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        using var input = await Input.CreateAsync(); input.Dialog.Show();
        await input.Dialog.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var expected = input.Dialog.ParameterControl("expected"); expected.Editor.NumberBox.Text = "21";
        Assert.That(await input.Dialog.ValidateConfigurationAsync(), Is.False);
        Assert.That(expected.Editor.NumberBox.IsEnabled, Is.True);
        Assert.That(expected.Editor.NumberBox.IsKeyboardFocusWithin, Is.True);
        Assert.That(input.Dialog.Issues.Single().Code, Is.EqualTo("PARAMETER_OUT_OF_RANGE"));
        Assert.That(input.Dialog.ResultDirectory, Is.Empty); Assert.That(input.Dialog.Overrides, Is.Empty);
        expected.Editor.NumberBox.Text = "13";
        Assert.That(await input.Dialog.ValidateConfigurationAsync(), Is.True);
        await input.AssertStoredPassAsync(input.Definition);
    });

    private sealed class PausedContext(SynchronizationContext original) : SynchronizationContext
    {
        private (SendOrPostCallback Callback, object? State)? queued;
        public override void Post(SendOrPostCallback callback, object? state)
        {
            Assert.That(queued, Is.Null); queued = (callback, state);
        }
        public Task<bool> Capture(Func<Task<bool>> operation)
        {
            SetSynchronizationContext(this);
            try { return operation(); }
            finally { SetSynchronizationContext(original); }
        }
        public void Resume()
        {
            Assert.That(queued, Is.Not.Null); var item = queued!.Value; queued = null;
            original.Post(item.Callback, item.State);
        }
    }

    private sealed record Input(string Root, string Dbc, string Log, TestCaseDefinition Definition, ProtocolRunConfigurationWindow Dialog) : IDisposable
    {
        public static async Task<Input> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "async-configuration-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            var dbc = Path.Combine(root, "packed.dbc");
            await File.WriteAllTextAsync(dbc, "BO_ 256 Packed: 8 ECU\n SG_ A : 0|8@1+ (2,3) [3|513] \"V\" ECU\n SG_ B : 8|8@1+ (2,3) [3|513] \"V\" ECU\n SG_ P : 16|8@1+ (2,3) [3|513] \"V\" ECU\n");
            var log = Path.Combine(root, "packed.asc");
            await File.WriteAllTextAsync(log, "base hex timestamps absolute\n0.99 2 100 Tx d 3 00 05 01\n1 2 100 Tx d 3 01 05 01\n");
            var hash = TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc));
            TestSignalCondition Condition(string name, TestOperand value) => new() { Signal = new(0x100, CanFrameFormat.Standard, null, "Packed", name, "V"), Value = value };
            var definition = new TestCaseDefinition { Name = "Independent async configuration", Dbc = new("packed.dbc", hash),
                Parameters = new List<TestParameterDefinition> { new() { Name = "expected", Type = TestParameterType.Number, Unit = "V",
                    DefaultValue = TestOperand.Numeric(5), Minimum = 3, Maximum = 20 } },
                Rules = new List<TestRuleDefinition> { new() { Name = "Physical snapshot", Trigger = Condition("A", TestOperand.Numeric(5)),
                    Target = Condition("B", TestOperand.Reference("expected")), Preconditions = new List<TestSignalCondition> { Condition("P", TestOperand.Numeric(5)) } } } };
            ProtocolTestWindowTests.LoadStylesAndLanguage(false);
            var dialog = new ProtocolRunConfigurationWindow(definition, [], Path.Combine(root, "runs"), new CustomDbcParser().ParseFile(dbc).Database, hash);
            var expected = dialog.ParameterControl("expected"); expected.Enabled.IsChecked = true; expected.Editor.NumberBox.Text = "13";
            return new(root, dbc, log, definition, dialog);
        }
        public async Task AssertStoredPassAsync(TestCaseDefinition definition)
        {
            var run = await new OfflineProtocolTestService().RunToStoreAsync(definition, Dbc, new(Log), Dialog.ResultDirectory, parameterOverrides: Dialog.Overrides);
            Assert.That(run.IsFinalized, Is.True); Assert.That(run.Summary.Verdict, Is.EqualTo(ProtocolRunVerdict.Pass));
            Assert.That(run.Summary.EndReason, Is.EqualTo(ProtocolRunEndReason.Completed));
            await using var reader = await ProtocolRunResultReader.OpenAsync(run.DirectoryPath);
            var row = (await reader.ReadAssertionsPageAsync(0, 100)).Entries.Single();
            Assert.That(row.Verdict, Is.EqualTo(ProtocolAssertionVerdict.Pass)); Assert.That(row.TriggerSeconds, Is.EqualTo(1m));
            Assert.That(row.ObservationSeconds, Is.EqualTo(1m)); Assert.That(row.Target!.NumericValue, Is.EqualTo(13));
            Assert.That(row.Target.EnumRawValue, Is.EqualTo(5)); Assert.That(row.Target.Source.FirstLine, Is.EqualTo(3));
            Assert.That(row.Target.AgeMilliseconds, Is.Zero); Assert.That(row.Preconditions.Single()!.NumericValue, Is.EqualTo(5));
            Assert.That(row.Preconditions.Single()!.Source.FirstLine, Is.EqualTo(3));
            Assert.That(reader.Definition.Parameters.Single().DefaultValue.Number, Is.EqualTo(5));
            Assert.That(reader.Summary!.Parameters.Single().Value.Number, Is.EqualTo(13));
            Assert.That(reader.Summary.Parameters.Single().Source, Is.EqualTo(ProtocolRunParameterSource.Override));
        }
        public void Dispose() { Dialog.Close(); Directory.Delete(Root, true); }
    }
}
