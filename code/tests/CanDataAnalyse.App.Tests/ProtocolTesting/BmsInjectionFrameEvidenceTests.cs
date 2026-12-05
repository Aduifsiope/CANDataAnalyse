using System.IO;
using System.Windows;
using System.Windows.Controls;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Core.Domain;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public sealed class BmsInjectionFrameEvidenceTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void SavedResultsAndHistoryExposeTheActualRelatedFrames(bool history) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await BmsInjectionExecutionWindowTests.Harness.CreateAsync();
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request());
        if (history)
        {
            Assert.That((await harness.Composition.Workspace.DisconnectAsync()).Succeeded, Is.True);
            await harness.Window.OpenInjectionResultsAsync(run.DirectoryPath);
        }
        var view = history ? harness.Window.InjectionHistory! : harness.Window.InjectionExecution!;
        var tabs = Descendants(view).OfType<TabControl>().Single(); tabs.SelectedIndex = 1;
        var labels = Descendants(view).OfType<TextBlock>().Select(block => block.Text).ToArray();
        Assert.That(labels, Does.Contain("证据报文"), "Raw evidence must be visible without opening technical error details.");
        var text = string.Join("\n", labels);
        Assert.That(text, Does.Contain("0x18FF7AE5").And.Contain("0x18FF7BE5").And.Contain("0x100"));
        var item = run.Execution.Tests[0];
        Assert.That(view.EvidenceFrames.Count, Is.EqualTo(3), "The reply and confirmation anchor are the same raw frame.");
        Assert.That(view.EvidenceFrames.Single(frame => frame.Role.Contains("业务目标采样")).Source!.SessionSequence, Is.EqualTo(item.Response!.Target!.Frame.SessionSequence));
        Assert.That(view.EvidenceFrames.Single(frame => frame.Source?.Frame.Id == BmsInjectionRequest.ReplyCanId).Role, Does.Contain("确认起点"));
        Assert.That(view.EvidenceText, Does.Contain("Data：05").And.Contain("CAN1").And.Contain("时间域："));
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(4), "Viewing evidence must not resend requests.");
    });

    [Test]
    public void SelectingAnotherActionOrCaseDoesNotKeepThePreviousFrames() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await BmsInjectionExecutionWindowTests.Harness.CreateAsync();
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request());
        var view = harness.Window.InjectionExecution!; var table = Descendants(view).OfType<DataGrid>().Single();
        var tabs = Descendants(view).OfType<TabControl>().Single(); tabs.SelectedIndex = 1;
        table.SelectedIndex = 0;
        Assert.That(view.EvidenceFrames.Count, Is.EqualTo(2));
        Assert.That(view.EvidenceFrames[0].Data, Does.Contain("10 0E"));
        Assert.That(view.EvidenceFrames.Any(frame => frame.Source?.Frame.Id == 256), Is.False);
        var list = Descendants(view).OfType<ListBox>().Single(); list.SelectedIndex = 1;
        table.SelectedIndex = 0;
        Assert.That(view.EvidenceFrames.Single(frame => frame.Source is not null).Source!.SessionSequence,
            Is.EqualTo(run.Execution.Tests[1].Steps[0].Execution.Reply!.Evidence.SessionSequence));
        Assert.That(tabs.SelectedIndex, Is.EqualTo(1));
        view.SetDefinition(new() { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "Empty", InjectionSuite = new() });
        Assert.That(view.EvidenceFrames, Is.Empty, "An empty document must not retain another case's evidence.");
        view.SetDefinition(harness.Definition);
        Assert.That(view.EvidenceFrames, Is.Empty);
        Assert.That(view.EvidenceNotice, Does.Contain("未执行"));
        Assert.That(Descendants(view).OfType<Button>().Single(button => button.Name == "CopyFrameEvidenceButton").IsEnabled, Is.False);
    });

    [TestCase(false)]
    [TestCase(true)]
    public void PreparationFailureShowsItsSampleOrAnExplicitMissingReason(bool sample) => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await BmsInjectionExecutionWindowTests.Harness.CreateAsync();
        var first = harness.Definition.InjectionSuite!.Tests[0];
        var definition = harness.Definition with { InjectionSuite = harness.Definition.InjectionSuite with { Tests =
            [first with { PreparationConditions = [first.Response!.Target with { Value = TestOperand.Numeric(99) }], PreparationTimeoutMilliseconds = TestOperand.Numeric(0) }] } };
        harness.Window.SetDefinition(definition);
        await harness.Window.LoadDbcAsync(Path.Combine(harness.Root, "input.dbc"));
        await harness.Window.SaveDocumentAsync(Path.Combine(harness.Root, "preparation.cantest.json"));
        if (!sample) harness.Scenario.SendSubmitted = (send, _) =>
        {
            var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
            harness.Scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
        };
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request() with { Definition = definition });
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.PreparationFailed));
        foreach (var history in new[] { false, true })
        {
            if (history) await harness.Window.OpenInjectionResultsAsync(run.DirectoryPath);
            var view = history ? harness.Window.InjectionHistory! : harness.Window.InjectionExecution!;
            if (sample)
            {
                Assert.That(view.EvidenceFrames.Count, Is.EqualTo(1));
                Assert.That(view.EvidenceFrames[0].Role, Is.EqualTo("准备条件采样"));
                Assert.That(view.EvidenceFrames[0].Data, Is.EqualTo("Data：05"));
                Assert.That(view.TargetText, Does.Contain("13"));
            }
            else { Assert.That(view.EvidenceFrames, Is.Empty); Assert.That(view.EvidenceNotice, Does.Contain("未取得")); }
        }
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(1));
    });

    [Test]
    public void UnsubmittedRequestsAreNotPresentedAsReceivedFrames()
    {
        var execution = new BmsInjectionExecutionResult(BmsInjectionOutcome.SendFailed, BmsInjectionRequest.Set(0x0101, 2m, 7));
        var evidence = BmsInjectionFrameEvidence.Request(execution, 1)!;
        Assert.That(evidence.Source, Is.Null);
        Assert.That(evidence.Role, Does.Contain("未确认提交"));
        Assert.That(evidence.Timing, Does.Contain("CAN2").And.Not.Contain("设备时间"));
        Assert.That(evidence.Note, Does.Contain("不是总线回读帧").And.Contain("未确认"));
        Assert.That(evidence.Data, Is.EqualTo("Data：01 01 D0 07 00 00 00 07"));
    }

    [Test]
    public void MissingBusinessDataDoesNotTurnTheInjectionReplyIntoTargetEvidence() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await BmsInjectionExecutionWindowTests.Harness.CreateAsync();
        harness.Scenario.SendSubmitted = (send, _) =>
        {
            var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
            var frames = new List<CanDeviceFrame> { CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0) };
            if (harness.Scenario.SendCallCount == 2) frames.Add(CanDeviceFrame.CreateClassicDataFrame(0x222, CanFrameFormat.Standard, [0]).WithDeviceTimestamp(101));
            harness.Scenario.EnqueueReceiveBatch(0, frames.ToArray());
        };
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request()).WaitAsync(TimeSpan.FromSeconds(8));
        var view = harness.Window.InjectionExecution!;
        Assert.That(run.Execution.Tests[0].Response!.State, Is.Not.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(view.EvidenceFrames.Any(frame => frame.Source?.Frame.Id == 256), Is.False);
        Assert.That(view.EvidenceNotice, Does.Contain("注入回复不代表业务通过"));
        Assert.That(view.EvidenceFrames.Any(frame => frame.Source?.Frame.Id == BmsInjectionRequest.ReplyCanId), Is.True);
        await harness.Window.OpenInjectionResultsAsync(run.DirectoryPath);
        Assert.That(harness.Window.InjectionHistory!.EvidenceText, Is.EqualTo(view.EvidenceText));
    });

    [Test]
    public void MissingDeviceTimeIsNotReplacedWithTheHostDate() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await BmsInjectionExecutionWindowTests.Harness.CreateAsync();
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request());
        var source = run.Execution.Tests[0].Response!.Target!.Frame with { DeviceRelativeTimeSeconds = null };
        var evidence = BmsInjectionFrameEvidence.Received("目标", source);
        Assert.That(evidence.Timing, Does.Contain("设备时间：不可用").And.Not.Contain(source.HostTimestamp.ToString("yyyy-MM-dd")));
        Assert.That(evidence.Trace, Does.Contain(source.HostTimestamp.ToString("O")));
        Assert.That(evidence.Data, Is.EqualTo("Data：05"));
    });

    [Test]
    public void ARejectedPreviousStepCannotBeShownAsASuccessfulIntervalAnchor() => ProtocolTestWindowTests.RunOnDispatcher(async () =>
    {
        await using var harness = await BmsInjectionExecutionWindowTests.Harness.CreateAsync();
        var first = harness.Definition.InjectionSuite!.Tests[0];
        var second = first.Steps[0] with { Id = Guid.NewGuid(), DelayAfterPreviousMilliseconds = TestOperand.Numeric(200) };
        var definition = harness.Definition with { InjectionSuite = harness.Definition.InjectionSuite with { Tests = [first with { Steps = [first.Steps[0], second] }] } };
        harness.Window.SetDefinition(definition);
        await harness.Window.LoadDbcAsync(Path.Combine(harness.Root, "input.dbc"));
        await harness.Window.SaveDocumentAsync(Path.Combine(harness.Root, "rejected.cantest.json"));
        harness.Scenario.SendSubmitted = (send, _) =>
        {
            var bytes = send.Frame.Data.ToArray(); bytes[6] = harness.Scenario.SendCallCount == 2 ? (byte)4 : (byte)0;
            harness.Scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
        };
        var run = await harness.Window.RunInjectionTestsAsync(harness.Request());
        Assert.That(run.Execution.End, Is.EqualTo(BmsInjectionSuiteEnd.CommunicationFailed));
        var view = harness.Window.InjectionExecution!; var table = Descendants(view).OfType<DataGrid>().Single();
        table.SelectedItem = table.Items.Cast<object>().Single(row => row.GetType().GetProperty("Kind")!.GetValue(row)!.ToString() == "Interval");
        Assert.That(view.EvidenceFrames, Is.Empty);
        Assert.That(view.EvidenceNotice, Does.Contain("前项尚未确认成功"));
        Assert.That(harness.Scenario.SendCallCount, Is.EqualTo(2));
    });

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Descendants(child)) yield return descendant;
    }
}
