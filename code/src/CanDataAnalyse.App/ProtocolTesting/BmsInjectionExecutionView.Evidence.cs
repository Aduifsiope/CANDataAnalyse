using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed partial class BmsInjectionExecutionView
{
    private readonly StackPanel evidenceRows = new();
    private readonly TextBlock evidenceNotice = Body();
    private readonly Button copyEvidence = ProtocolTestUi.Button("Injection.View.CopyFrames", ButtonIcon.Copy);
    private int? runningChannel;
    internal IReadOnlyList<BmsInjectionFrameEvidence> EvidenceFrames { get; private set; } = [];
    internal string EvidenceText => string.Join(Environment.NewLine + Environment.NewLine, EvidenceFrames.Select(frame => frame.CopyText));
    internal string EvidenceNotice => evidenceNotice.Text;

    private FrameworkElement CreateEvidencePanel()
    {
        var panel = new StackPanel();
        var title = new DockPanel { Margin = new(0, 0, 0, 4) };
        copyEvidence.Name = "CopyFrameEvidenceButton"; copyEvidence.Width = 32; copyEvidence.Padding = new(5); copyEvidence.Margin = new(6, 0, 0, 0);
        StyleTool(copyEvidence);
        copyEvidence.SetResourceReference(ContentControl.ContentTemplateProperty, "IconOnlyButtonContent");
        copyEvidence.SetResourceReference(ToolTipProperty, "Injection.View.CopyFrames");
        copyEvidence.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, "Injection.View.CopyFrames");
        DockPanel.SetDock(copyEvidence, Dock.Right); title.Children.Add(copyEvidence);
        var heading = Heading(TextPresentation.SectionSize); heading.Text = "证据报文"; heading.VerticalAlignment = VerticalAlignment.Center;
        title.Children.Add(heading); panel.Children.Add(title);
        evidenceNotice.Foreground = ExecutionBrush("AuthoringMuted"); panel.Children.Add(evidenceNotice); panel.Children.Add(evidenceRows);
        copyEvidence.Click += (_, _) =>
        {
            if (EvidenceFrames.Count == 0) return;
            try { Clipboard.SetText(EvidenceText); }
            catch (ExternalException) { evidenceNotice.Text = "剪贴板正忙，未复制报文。"; evidenceNotice.Visibility = Visibility.Visible; }
        };
        return panel;
    }

    private void SetEvidence(IReadOnlyList<BmsInjectionFrameEvidence> frames, string notice)
    {
        evidenceNotice.Text = notice; evidenceNotice.Visibility = notice.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        copyEvidence.IsEnabled = frames.Count > 0;
        if (EvidenceFrames.SequenceEqual(frames)) return;
        EvidenceFrames = frames; evidenceRows.Children.Clear();
        var divider = ExecutionBrush("AuthoringDivider");
        var layer = ExecutionBrush("AuthoringField");
        foreach (var frame in frames)
        {
            var panel = new StackPanel { ToolTip = frame.Trace };
            var role = Heading(14); role.Text = frame.Role; panel.Children.Add(role);
            foreach (var text in new[] { frame.Timing, frame.Identity })
            {
                var metadata = Body(); metadata.Text = text; metadata.Margin = new(0, 3, 0, 0);
                panel.Children.Add(metadata);
            }
            var data = Body(); data.Text = frame.Data; data.FontFamily = new("Consolas");
            panel.Children.Add(new Border { Background = layer, Padding = new(8, 6, 8, 6), Margin = new(0, 6, 0, 4), Child = data });
            var note = Body(); note.Text = frame.Note; note.FontSize = TextPresentation.CaptionSize; note.Foreground = ExecutionBrush("AuthoringMuted");
            panel.Children.Add(note);
            evidenceRows.Children.Add(new Border { BorderBrush = divider, BorderThickness = new(0, 1, 0, 0),
                Padding = new(0, 10, 0, 10), Child = panel });
        }
    }

    private void RefreshEvidence(TestInjectionDefinition test, StepRow row, BmsInjectionItemExecution? completed)
    {
        var executions = completed?.Steps ?? (latest?.TestId == test.Id ? latest.Steps : []);
        var observed = Observed(test, row, completed);
        var channel = saved?.ChannelIndex ?? runningChannel ?? executions.FirstOrDefault(step => step.Execution.Reply is not null)?.Execution.Reply?.Evidence.ChannelIndex ?? observed?.Target?.Frame.ChannelIndex;
        var frames = new List<BmsInjectionFrameEvidence>(); var notice = "";
        void Receive(string role, OnlineCanFrame? frame, string? note = null)
        {
            if (frame is null) return;
            var entry = BmsInjectionFrameEvidence.Received(role, frame, note);
            var duplicate = frames.FindIndex(value => value.Source is { } source && frame.SessionSequence > 0 && source.SessionId == frame.SessionId &&
                source.SessionSequence == frame.SessionSequence && value.Identity == entry.Identity && value.Data == entry.Data && value.Timing == entry.Timing);
            if (duplicate < 0) frames.Add(entry);
            else
            {
                var previous = frames[duplicate];
                frames[duplicate] = previous with
                {
                    Role = previous.Role.Contains(role, StringComparison.Ordinal) ? previous.Role : previous.Role + " / " + role,
                    Note = note is null || previous.Note.Contains(note, StringComparison.Ordinal) ? previous.Note : previous.Note + "；" + note
                };
            }
        }
        void Action(BmsInjectionExecutionResult? execution)
        {
            if (execution is null) return;
            if (BmsInjectionFrameEvidence.Request(execution, channel) is { } request) frames.Add(request);
            Receive("注入回复", execution.Reply?.Evidence);
        }
        if (row.Kind == RowKind.Action)
        {
            Action(row.Execution?.Execution);
            if (row.Execution is null) notice = "该步骤未执行，暂无请求或回复证据。";
            else if (row.Execution.Execution.Reply is null) notice = "未取得本次匹配回复；不能据此断定注入未生效。";
        }
        else if (row.Kind == RowKind.PreparationCheck)
        {
            Receive("准备条件采样", row.Check?.Sample?.Frame, row.Check?.Sample?.InvalidReason);
            if (row.Check?.Sample is null) notice = "未取得该准备条件的采样报文。";
        }
        else if (row.ResponseCheck is { } check)
        {
            Action(executions.FirstOrDefault(step => step.StepId == check.TriggerStepId)?.Execution);
            Receive("确认起点", observed?.ConfirmationEvidence);
            Receive("业务目标采样", observed?.Target?.Frame, observed?.Target?.InvalidReason);
            Receive("首个无效目标采样", observed?.FirstInvalidTarget?.Frame, observed?.FirstInvalidTarget?.InvalidReason);
            Receive("上下文异常", observed?.ContextEvidence, observed?.ContextError);
            if (observed?.Target is null) notice = "未取得用于本次业务结论的目标采样报文；注入回复不代表业务通过。";
        }
        else if (row.Step is { } next)
        {
            var index = test.Steps.ToList().FindIndex(step => step.Id == next.Id);
            var previous = index > 0 ? executions.FirstOrDefault(step => step.StepId == test.Steps[index - 1].Id)?.Execution : null;
            if (previous?.Succeeded == true) Receive("前项成功回复（间隔参考）", previous.Reply?.Evidence);
            if (frames.Count == 0) notice = "前项尚未确认成功，未形成间隔起点证据。";
        }
        SetEvidence(frames, notice);
    }
}
