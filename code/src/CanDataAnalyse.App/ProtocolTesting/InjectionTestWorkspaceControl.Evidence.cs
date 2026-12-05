using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using CanDataAnalyse.App.Controls;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

public partial class InjectionTestWorkspaceControl
{
    private const int EvidencePreconditionPageSize = 5;
    private int evidencePreconditionOffset;
    private InstanceRow? evidenceRow;
    private bool suppressDetailsToggle;

    private void PassedDetails_Changed(object sender, RoutedEventArgs e)
    { if (!suppressDetailsToggle && !loading) RefreshEvidence(); }

    private void RefreshEvidence()
    {
        var document = TextPresentation.Document();
        EvidencePageControls.Visibility = Visibility.Collapsed;
        EvidenceText.Document = document; SourceBox.ItemsSource = null; ViewSourceButton.IsEnabled = false;
        ReviewEvidenceButton.IsEnabled = false; PassedDetailsToggle.Visibility = Visibility.Collapsed;
        if (liveOnlineView || InstanceGrid.SelectedItem is not InstanceRow row || Workspace.Results is not { } reader)
        { evidenceRow = null; evidencePreconditionOffset = 0; return; }
        if (!ReferenceEquals(evidenceRow, row))
        {
            evidenceRow = row; evidencePreconditionOffset = 0;
            suppressDetailsToggle = true; PassedDetailsToggle.IsChecked = false; suppressDetailsToggle = false;
        }
        ReviewEvidenceButton.IsEnabled = !busy && !Workspace.IsBusy && (reader.Summary ?? Workspace.LastRun?.Summary) is not null;
        var collapsedPass = row.Assertion?.Verdict == ProtocolAssertionVerdict.Pass && reader.Summary?.Online is not null;
        PassedDetailsToggle.Visibility = collapsedPass ? Visibility.Visible : Visibility.Collapsed;
        var id = row.Assertion?.RuleId ?? row.Audit!.RuleId;
        var definition = reader.Definition.Rules.FirstOrDefault(rule => rule.Id == id);
        var text = new ProtocolResultExplanation(reader.Definition, (reader.Summary ?? Workspace.LastRun?.Summary)?.Parameters);
        var sources = new List<SourceChoice>();
        Table table = null!;

        document.Blocks.Add(TextPresentation.Title(row.RuleName));
        document.Blocks.Add(TextPresentation.Caption(ProtocolTestUi.Format(row.Assertion is null ? "Test.Evidence.Candidate" : "Test.Evidence.Instance", row.Number, Format(row.Trigger))));
        document.Blocks.Add(new Paragraph(new Run(row.Verdict)) { FontSize = 16, FontWeight = FontWeights.Bold, Foreground = row.VerdictBrush, Margin = new Thickness(0, 0, 0, 8) });
        var explanation = row.Assertion is { } decision ? text.For(decision) : text.For(row.Audit!);
        document.Blocks.Add(TextPresentation.Section(ProtocolTestUi.Text("Test.Explanation.RequirementTitle")));
        document.Blocks.Add(TextPresentation.Body(explanation.Requirement));
        document.Blocks.Add(TextPresentation.Section(ProtocolTestUi.Text("Test.Explanation.ConclusionTitle")));
        document.Blocks.Add(TextPresentation.Body(explanation.Conclusion));
        var facts = FieldsTable();
        foreach (var fact in explanation.Facts) FieldRow(facts, fact.Key, fact.Value, fact.IsMismatch ? Brushes.Firebrick : null);
        document.Blocks.Add(facts);
        if (explanation.Note is not null) document.Blocks.Add(TextPresentation.Caption(explanation.Note));
        if (collapsedPass && PassedDetailsToggle.IsChecked != true) { SizeEvidenceColumns(); return; }
        document.Blocks.Add(TextPresentation.Section(ProtocolTestUi.Text("Test.Explanation.TimelineTitle")));
        var timeline = new Table { Name = "DecisionTimeline", CellSpacing = 0, Margin = new Thickness(0) };
        timeline.Columns.Add(new TableColumn()); timeline.Columns.Add(new TableColumn()); timeline.RowGroups.Add(new TableRowGroup());
        foreach (var step in explanation.Steps)
        {
            var entry = new TableRow(); entry.Cells.Add(TextPresentation.FieldLabel(ProtocolResultExplanation.Number(step.Time) + " s\n" + step.Event));
            var details = new TableCell(TextPresentation.Body(step.Detail)) { Padding = new Thickness(0, 3, 0, 8) };
            if (step.Sources.Count > 0) details.Blocks.Add(TextPresentation.Caption(string.Join("; ", step.Sources.Select(ProtocolResultExplanation.SourceLabel))));
            entry.Cells.Add(details); timeline.RowGroups[0].Rows.Add(entry);
        }
        document.Blocks.Add(timeline);
        document.Blocks.Add(TextPresentation.Section(ProtocolTestUi.Text("Test.Explanation.DetailTitle")));
        Section("Test.Evidence.Conclusion");
        Field("Test.Reason", row.Reason, row.VerdictBrush);
        if (row.Assertion is { } assertion)
        {
            Field("Test.AssertionMode", ProtocolTestUi.Text("Test.Assertion." + assertion.AssertionMode));
            if (assertion.ResponseSatisfaction is { } satisfaction) Field("Test.ResponseSatisfaction", ProtocolTestUi.Text("Test.Response." + satisfaction));
            if (assertion.RelatedInstanceNumber is { } related) Field("Test.Evidence.RelatedInstance", "#" + related);
            Section("Test.Evidence.Timing");
            Field("Test.TriggerSeconds", assertion.TriggerSeconds); Field("Test.HoldConfirmation", assertion.HoldConfirmationSeconds);
            if (assertion.DeadlineSeconds is not null) Field("Test.Deadline", assertion.DeadlineSeconds);
            Field("Test.ObservationSeconds", assertion.ObservationSeconds);
            if (assertion.AssertionMode == TestAssertionMode.TimedResponse) Field("Test.ActualResponse", assertion.ActualResponseMilliseconds);
            Section("Test.Trigger");
            Field("Test.Evidence.Signal", definition is null ? null : SignalText(definition.Trigger.Signal));
            if (definition is not null) Condition(definition.Trigger);
            Source(ProtocolTestUi.Text("Test.Trigger"), assertion.TriggerSource);
            Sample("Test.Target", assertion.Target, definition?.Target);
            var preconditionEnd = Math.Min(assertion.Preconditions.Count, evidencePreconditionOffset + EvidencePreconditionPageSize);
            EvidencePageControls.Visibility = assertion.Preconditions.Count > EvidencePreconditionPageSize ? Visibility.Visible : Visibility.Collapsed;
            EvidencePageText.Text = ProtocolTestUi.Format("Test.Evidence.PreconditionPage", evidencePreconditionOffset + 1, preconditionEnd, assertion.Preconditions.Count);
            PreviousEvidencePageButton.IsEnabled = evidencePreconditionOffset > 0;
            NextEvidencePageButton.IsEnabled = preconditionEnd < assertion.Preconditions.Count;
            for (var i = evidencePreconditionOffset; i < preconditionEnd; i++)
                Sample("Test.Preconditions", assertion.Preconditions[i], definition?.Preconditions.ElementAtOrDefault(i), i + 1);
            if (assertion.TransitionBaseline is not null) Sample("Test.TransitionBaseline", assertion.TransitionBaseline, definition?.Target);
            if (assertion.InitialTarget is not null) Sample("Test.InitialTarget", assertion.InitialTarget, definition?.Target);
            if (assertion.InitialTrigger is not null) Sample("Test.InitialTrigger", assertion.InitialTrigger, definition?.Trigger);
            if (assertion.FinalTrigger is not null) Sample("Test.FinalTrigger", assertion.FinalTrigger, definition?.Trigger);
            if (assertion.CompletionSource is not null || assertion.EvidenceGapSource is not null)
            {
                Section("Test.Evidence.OtherSources");
                Source(ProtocolTestUi.Text("Test.Completion"), assertion.CompletionSource, true);
                Source(ProtocolTestUi.Text("Test.EvidenceGap"), assertion.EvidenceGapSource, true);
            }
        }
        else if (row.Audit is { } audit)
        {
            if (audit.RelatedInstanceNumber is { } related) Field("Test.Evidence.RelatedInstance", "#" + related);
            Section("Test.Evidence.Timing");
            Field("Test.TriggerSeconds", audit.TriggerSeconds); Field("Test.ObservationSeconds", audit.ObservationSeconds); Field("Test.Deadline", audit.EndSeconds);
            Section("Test.Trigger"); Field("Test.Evidence.Signal", definition is null ? null : SignalText(definition.Trigger.Signal));
            Source(ProtocolTestUi.Text("Test.Trigger"), audit.TriggerSource); Source(ProtocolTestUi.Text("Test.Completion"), audit.EndSource, true);
        }
        Section("Test.Evidence.Traceability");
        Field("Test.RuleId", id); Field("Test.RunId", reader.RunId); Field("Test.Version", reader.Definition.UserVersion);
        Field("Test.CaseHash", reader.CaseContentHash);
        if (reader.SourceCase is { } sourceCase)
        {
            Field("Test.Evidence.SourceCase", Path.GetFileName(sourceCase.FilePath));
            Field("Test.Evidence.SourceCaseHash", sourceCase.ContentHash);
        }
        SourceBox.ItemsSource = sources; SourceBox.SelectedIndex = sources.Count == 0 ? -1 : 0;
        ViewSourceButton.IsEnabled = !busy && !Workspace.IsRunning && SourceBox.SelectedItem is SourceChoice;
        SizeEvidenceColumns();
        EvidenceText.ScrollToHome();

        void Section(string key, int? number = null)
        {
            var title = ProtocolTestUi.Text(key) + (number is null ? "" : " #" + number);
            var heading = TextPresentation.Section(title); heading.FontSize = 14; document.Blocks.Add(heading);
            table = FieldsTable(); document.Blocks.Add(table);
        }
        Table FieldsTable()
        {
            var fields = new Table { CellSpacing = 0, Margin = new Thickness(0) };
            fields.Columns.Add(new TableColumn { Width = new GridLength(145) }); fields.Columns.Add(new TableColumn { Width = GridLength.Auto });
            fields.RowGroups.Add(new TableRowGroup()); return fields;
        }
        void Field(string key, object? value, Brush? brush = null) => FieldRow(table, key, value, brush);
        void FieldRow(Table fields, string key, object? value, Brush? brush = null)
        {
            var field = new TableRow();
            var label = TextPresentation.FieldLabel(ProtocolTestUi.Text(key) + ":");
            if (brush is not null) label.Foreground = brush;
            field.Cells.Add(label);
            field.Cells.Add(new TableCell(new Paragraph(new Run(Format(value))) { Margin = new Thickness(0) }) { Padding = new Thickness(0, 3, 0, 3), Foreground = brush ?? Brushes.Black });
            fields.RowGroups[0].Rows.Add(field);
        }
        void Source(string label, ProtocolEvidenceSource? source, bool includeLabel = false)
        {
            if (source is null) return;
            Field("Test.Evidence.Source", (includeLabel ? label + " / " : "") + ProtocolResultExplanation.SourceLabel(source));
            sources.Add(new(label, source));
            if (source.Recording is not { } recording) return;
            Field("Test.Evidence.DeviceTime", $"{recording.TimeDomainId} / epoch {recording.Epoch} / seq {recording.SessionSequence} / raw {recording.RawTimestamp}");
            Field("Test.Evidence.Transport", $"CAN{recording.ChannelIndex + 1} / {recording.Direction}");
            Field("Test.Evidence.TimestampCounter", $"zero {recording.ZeroRawTimestamp} / wraps {recording.WrapCount} / tick {recording.TickDurationNumerator}/{recording.TickDurationDenominator}");
            Field("Test.Evidence.Metadata", $"{Path.GetFileName(recording.MetadataPath)} : {recording.MetadataLine}");
            sources.Add(new(ProtocolTestUi.Format("Test.MetadataSource", label),
                new(recording.MetadataPath, source.RecordNumber, recording.MetadataLine, recording.MetadataLine) { Recording = recording }));
        }
        void Sample(string key, ProtocolSampleEvidence? sample, TestSignalCondition? condition, int? number = null)
        {
            if (sample is null && condition is null) return;
            Section(key, number);
            Field("Test.Evidence.Signal", SignalText(sample?.Signal ?? condition!.Signal));
            var match = text.Matches(sample, condition);
            var normalExit = key == "Test.FinalTrigger" && row.Assertion?.ReasonCode == "CONSTRAINT_CONDITION_EXITED";
            var mismatchBrush = match == false && !normalExit ? Brushes.Firebrick : null;
            if (condition is not null) Condition(condition, mismatchBrush);
            Field("Test.Explanation.SampleAssessment", ProtocolTestUi.Text(normalExit ? "Test.Explanation.NormalExit" :
                match is null ? "Test.Explanation.SampleUnknown" : match.Value ? "Test.Explanation.SampleMatched" : "Test.Explanation.SampleMismatched"),
                match is null ? Brushes.DarkGoldenrod : mismatchBrush);
            if (sample is null) { Field("Test.ActualValue", null); return; }
            // Raw bits are retained even for numeric signals; only the frozen operand determines enum presentation.
            Field("Test.ActualValue", text.Actual(sample, condition), mismatchBrush); Field("Test.SampleSeconds", sample.SampleSeconds); Field("Test.AgeMilliseconds", sample.AgeMilliseconds);
            if (!string.IsNullOrWhiteSpace(sample.Signal.Unit)) Field("Test.Unit", sample.Signal.Unit);
            Field("Test.ValidityMilliseconds", sample.DataValidity.Milliseconds);
            Field("Test.ValiditySource", ProtocolTestUi.Text("Test.ValiditySource." + sample.DataValidity.Source));
            if (sample.InvalidReason is not null) Field("Test.Evidence.InvalidSample", ProtocolIssueText.Reason(sample.InvalidReason), Brushes.DarkGoldenrod);
            Source(ProtocolTestUi.Text(key) + (number is null ? "" : " #" + number), sample.Source);
        }
        void Condition(TestSignalCondition condition, Brush? mismatchBrush = null)
        {
            Field("Test.Comparison", ProtocolTestUi.Text("Test.Compare." + condition.Comparison), mismatchBrush);
            Field("Test.ExpectedValue", text.ExpectedCondition(condition), mismatchBrush);
            if (!text.IsEnum(condition.Value) && condition.Comparison is TestComparison.Equal or TestComparison.NotEqual)
                Field("Test.Tolerance", text.Expected(condition.Tolerance));
        }
        static string Format(object? value) => value switch
        { null => "--", decimal number => number.ToString("G29", CultureInfo.CurrentCulture), _ => value.ToString() ?? "--" };
    }

    private void PreviousEvidencePage_Click(object sender, RoutedEventArgs e)
    { if (PreviousEvidencePageButton.IsEnabled) { evidencePreconditionOffset = Math.Max(0, evidencePreconditionOffset - EvidencePreconditionPageSize); RefreshEvidence(); } }
    private void NextEvidencePage_Click(object sender, RoutedEventArgs e)
    { if (NextEvidencePageButton.IsEnabled) { evidencePreconditionOffset += EvidencePreconditionPageSize; RefreshEvidence(); } }

    private void SizeEvidenceColumns()
    {
        // FlowDocument tables do not distribute star widths like a Grid. Use the current viewport instead.
        var width = Math.Max(200, EvidenceText.ActualWidth - EvidenceText.Padding.Left - EvidenceText.Padding.Right - SystemParameters.VerticalScrollBarWidth - 4);
        foreach (var table in EvidenceText.Document.Blocks.OfType<Table>())
        {
            var labelWidth = Math.Min(table.Name == "DecisionTimeline" ? 105 : 145, width * .42);
            table.Columns[0].Width = new GridLength(labelWidth);
            table.Columns[1].Width = new GridLength(width - labelWidth);
        }
    }
}
