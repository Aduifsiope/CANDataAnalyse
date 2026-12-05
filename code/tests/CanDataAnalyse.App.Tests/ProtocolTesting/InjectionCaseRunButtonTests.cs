using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.App.Tests.Online;
using CanDataAnalyse.Devices.Injection;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
[Explicit("Uses the real workbench and a virtual CAN device only.")]
public sealed class InjectionCaseRunButtonTests
{
    [TestCase(980, 650)]
    [TestCase(1440, 880)]
    public void OnlyTheSelectedExecutionCaseExposesItsInlineRunButton(int width, int height) => WorkbenchDevicePageTests.Run(async (_, main, _, _) =>
    {
        var root = WorkbenchIntegrationTests.NewDirectory();
        WorkbenchIntegrationTests.Click(main, "ProtocolTestButton");
        var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        try
        {
            await WorkbenchInjectionPageTests.ConfigureCase(page, root, true);
            main.Width = width; main.Height = height;
            var view = page.InjectionExecution!; var cases = Cases(view);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var first = RowButton(cases, 0); var second = RowButton(cases, 1);
            Assert.That(first.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(second.Visibility, Is.Not.EqualTo(Visibility.Visible));
            cases.SelectedIndex = 1; await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.That(first.Visibility, Is.Not.EqualTo(Visibility.Visible));
            Assert.That(second.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(second.IsEnabled, Is.True);
            Assert.That(second.ToolTip?.ToString(), Does.Contain("第二项"));
            Assert.That(main.FindName("PrepareInjectionButton"), Is.Null);
            Assert.That(main.FindName("RunInjectionSelectionButton"), Is.Null);
            var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-case-run"); Directory.CreateDirectory(output);
            var content = (FrameworkElement)main.Content;
            ProtocolTestWindowTests.Render(main, (int)content.ActualWidth, (int)content.ActualHeight, Path.Combine(output, $"case-row-{width}.png"));
        }
        finally { await page.DisposeAsync(); Directory.Delete(root, true); }
    });

    [Test]
    public void InlineRunCompletesPreparationAndTheClickedCaseOnceWithoutASecondStart() => WorkbenchDevicePageTests.Run(async (_, main, workspace, scenario) =>
    {
        var root = WorkbenchIntegrationTests.NewDirectory();
        WorkbenchIntegrationTests.Click(main, "ProtocolTestButton");
        var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var configured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = new DispatcherTimer(DispatcherPriority.Background, main.Dispatcher) { Interval = TimeSpan.FromMilliseconds(10) };
        try
        {
            await WorkbenchInjectionPageTests.ConfigureCase(page, root, true);
            var id = page.Workspace.Document.Definition.InjectionSuite!.Tests[1].Id;
            var cases = Cases(page.InjectionExecution!); cases.SelectedIndex = 1;
            scenario.SendSubmitted = (send, _) =>
            {
                if (scenario.SendCallCount == 1) { entered.TrySetResult(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Virtual SDK was not released."); }
                WorkbenchInjectionPageTests.Reply(scenario, send);
            };
            monitor.Tick += async (_, _) =>
            {
                var dialog = main.OwnedWindows.OfType<BmsInjectionRunConfigurationWindow>().FirstOrDefault();
                if (dialog is null) return; monitor.Stop();
                try
                {
                    dialog.OutputBox.Text = Path.Combine(root, "runs");
                    Assert.That(await dialog.ValidateAsync(), Is.True);
                    Assert.That(dialog.Request!.SelectedTestIds, Is.EqualTo(new[] { id }));
                    Assert.That(dialog.Request.ManualStart, Is.Null);
                    cases.SelectedIndex = 0;
                    var start = BmsInjectionFrameEvidenceTests.Descendants(dialog).OfType<Button>().Single(button => button.Name == "StartInjectionRunButton");
                    start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); configured.TrySetResult();
                }
                catch (Exception error) { configured.TrySetException(error); dialog.Close(); }
            };
            monitor.Start(); RowButton(cases, 1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await configured.Task.WaitAsync(TimeSpan.FromSeconds(5)); await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var index = 0; index < 2; index++)
            {
                cases.SelectedIndex = index;
                var button = RowButton(cases, index); Assert.That(button.IsEnabled, Is.False);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Assert.That(scenario.SendCallCount, Is.EqualTo(1));
            release.Set();
            await Until(() => !page.Workspace.IsBusy && page.Workspace.LastInjectionRun is not null);
            var run = page.Workspace.LastInjectionRun!;
            Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.Completed));
            Assert.That(run.Execution.Tests.Select(test => test.TestId), Is.EqualTo(new[] { id }));
            Assert.That(run.Execution.Tests.Single().Steps.Count, Is.EqualTo(2));
            var steps = run.Execution.Tests.Single().Steps;
            Assert.That(steps[0].IsPreparation, Is.True); Assert.That(steps[1].IsPreparation, Is.False);
            Assert.That(steps.Select(step => step.Execution.Request!.RawValue), Is.EqualTo(new uint[] { 3600, 2000 }));
            Assert.That(run.Execution.Tests.Single().Response!.State, Is.EqualTo(BmsInjectionResponseState.Passed));
            Assert.That(scenario.SendCallCount, Is.EqualTo(2));
            await page.OpenInjectionResultsAsync(run.DirectoryPath);
            var history = Cases(page.InjectionHistory!);
            foreach (var index in new[] { 0, 1 })
            {
                history.SelectedIndex = index; var button = RowButton(history, index);
                Assert.That(button.Visibility, Is.EqualTo(Visibility.Collapsed)); Assert.That(button.IsEnabled, Is.False);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Assert.That(scenario.SendCallCount, Is.EqualTo(2));
        }
        finally { release.Set(); monitor.Stop(); await page.DisposeAsync(); Directory.Delete(root, true); }
    });

    [Test]
    public void CancelingInlineRunConfigurationSendsNothingAndRestoresTheButton() => WorkbenchDevicePageTests.Run(async (_, main, _, scenario) =>
    {
        var root = WorkbenchIntegrationTests.NewDirectory(); WorkbenchIntegrationTests.Click(main, "ProtocolTestButton");
        var page = (InjectionTestWorkspaceControl)main.FindName("InjectionWorkspace");
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = new DispatcherTimer(DispatcherPriority.Background, main.Dispatcher) { Interval = TimeSpan.FromMilliseconds(10) };
        try
        {
            await WorkbenchInjectionPageTests.ConfigureCase(page, root, false);
            monitor.Tick += (_, _) =>
            {
                var dialog = main.OwnedWindows.OfType<BmsInjectionRunConfigurationWindow>().FirstOrDefault();
                if (dialog is null) return; monitor.Stop(); dialog.Close(); closed.TrySetResult();
            };
            var cases = Cases(page.InjectionExecution!); monitor.Start(); RowButton(cases, 0).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(5)); await Until(() => RowButton(cases, 0).IsEnabled);
            Assert.That(scenario.SendCallCount, Is.Zero); Assert.That(page.Workspace.LastInjectionRun, Is.Null);
        }
        finally { monitor.Stop(); await page.DisposeAsync(); Directory.Delete(root, true); }
    });

    private static async Task Until(Func<bool> ready)
    {
        var end = DateTime.UtcNow.AddSeconds(8);
        while (!ready()) { if (DateTime.UtcNow >= end) Assert.Fail("The inline run did not reach the expected state."); await Task.Delay(10); }
    }

    internal static ListBox Cases(BmsInjectionExecutionView view) => (ListBox)view.FindName("ExecutionCaseList");
    internal static Button RowButton(ListBox cases, int index)
    {
        cases.UpdateLayout();
        var item = (ListBoxItem)cases.ItemContainerGenerator.ContainerFromIndex(index);
        Assert.That(item, Is.Not.Null); item.ApplyTemplate(); item.UpdateLayout();
        var buttons = Visuals(item).OfType<Button>().Where(button => ButtonIcon.GetGlyph(button) == ButtonIcon.Play).ToArray();
        Assert.That(buttons.Length, Is.EqualTo(1), "Each execution case needs its own run button. Found: " + string.Join(", ", Visuals(item).OfType<Button>().Select(button => button.Name + ":" + button.Content)));
        return buttons.Single();
    }
    private static IEnumerable<DependencyObject> Visuals(DependencyObject parent)
    {
        yield return parent;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            foreach (var child in Visuals(VisualTreeHelper.GetChild(parent, index))) yield return child;
    }
}
