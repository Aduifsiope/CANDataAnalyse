using System.Globalization;
using System.IO;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.Charting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.SignalDecoding;
using ScottPlot;
using SkiaSharp;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolReportPdf
{
    public static async Task WriteAsync(string path, ProtocolReportContext context)
    {
        var text = context.Text;
        using var pdf = new Pages(path, context);
        pdf.Heading(text.T("Report.Title"), 21);
        pdf.Text(context.Definition.Name, 16);
        pdf.Text(text.T("Test.RunVerdict." + context.Summary.Verdict), 22, context.Summary.Verdict == ProtocolRunVerdict.Fail);
        pdf.Section(text.T("Report.Overview"));
        foreach (var item in context.Overview()) pdf.Field(text.T(item.Key), text.Value(item.Value));
        if (context.Summary.Parameters.Count > 0) pdf.Section(text.T("Report.Parameters"));
        foreach (var parameter in context.Summary.Parameters)
            pdf.Field(parameter.Name, $"{text.Value(parameter.Value.Number)} {parameter.Unit} / {text.T("Report.ParameterSource." + parameter.Source)}" +
                (parameter.Value.Enumeration is { } enumeration ? $" / {enumeration.Name} ({enumeration.RawValue})" : ""));
        pdf.Section(text.T("Report.Inputs"));
        pdf.Field(text.T("Report.DbcHash"), context.Summary.DbcContentHash);
        pdf.Field(text.T("Report.File"), context.Definition.Dbc?.FileName ?? "--");
        foreach (var file in context.Summary.InputFiles)
        {
            pdf.Field(Path.GetFileName(file.FilePath), file.ContentHash);
            pdf.Text(file.ByteLength is { } length ? $"{text.T("Report.Prefix")}: {length}" : text.T("Report.WholeFile"), 9);
        }
        foreach (var issue in context.Summary.InputIssues) pdf.Field(text.T("Report.InputIssue"), issue.Code + " / " + ProtocolReportText.Source(issue.Source), true);
        pdf.Section(text.T("Report.RuleSummary"));
        foreach (var row in context.Summary.Rules)
        {
            pdf.Text(context.RuleName(row.RuleId), 12);
            pdf.Field(text.T("Test.RuleId"), row.RuleId.ToString());
            pdf.Text($"{text.T("Test.RuleVerdict." + row.Verdict)} ({row.Verdict}) / {text.T("Test.Count.Triggers")}: {row.TriggerCount} / " +
                $"{text.T("Test.Count.Passed")}: {row.Passed} / {text.T("Test.Count.Violations")}: {row.Violations} / {text.T("Test.Count.Indeterminate")}: {row.Indeterminate}", 10, row.Violations > 0);
            pdf.Text($"{text.T("Test.Count.NotApplicable")}: {row.NotApplicable} / {text.T("Test.Count.Canceled")}: {row.CanceledCount} / " +
                $"{text.T("Test.Count.Replaced")}: {row.ReplacedCount} / {text.T("Test.Count.Ignored")}: {row.IgnoredCount} / {text.T("Test.Count.Pending")}: {row.PendingCount}", 9);
        }
        pdf.Section(text.T("Report.Problems"));
        var issues = 0L;
        await foreach (var row in context.Assertions().ConfigureAwait(false))
            if (row.Verdict is ProtocolAssertionVerdict.Violation or ProtocolAssertionVerdict.Indeterminate)
            { issues++; pdf.Text($"{context.RuleName(row.RuleId)} / #{row.InstanceNumber} / {text.Value(row.TriggerSeconds)} s / {text.T("Test.InstanceVerdict." + row.Verdict)}", 10, row.Verdict == ProtocolAssertionVerdict.Violation); pdf.Text(text.Reason(row.ReasonCode) + " (" + row.ReasonCode + ")", 9); }
        if (issues == 0) pdf.Text(text.T("Report.NoProblems"));
        var firstInstance = true;
        await foreach (var row in context.Assertions().ConfigureAwait(false))
        {
            var rule = context.Definition.Rules.First(rule => rule.Id == row.RuleId);
            var expanded = ProtocolReportEvidence.Expand(context, row);
            if (expanded) pdf.NewPage();
            if (firstInstance) { pdf.Section(text.T("Report.Instances")); firstInstance = false; }
            pdf.Heading($"{rule.Name} / #{row.InstanceNumber}", 15);
            pdf.Text(text.T("Test.InstanceVerdict." + row.Verdict) + " / " + text.Reason(row.ReasonCode), 12, row.Verdict == ProtocolAssertionVerdict.Violation);
            pdf.Field(text.T("Test.RuleId"), rule.Id.ToString()); pdf.Field(text.T("Report.ReasonCode"), row.ReasonCode);
            pdf.Field(text.T("Test.AssertionMode"), text.T("Test.Assertion." + row.AssertionMode));
            pdf.Field(text.T("Test.Trigger"), text.Condition(rule.Trigger, context.Summary, context.Definition));
            pdf.Field(text.T("Test.Target"), text.Condition(rule.Target, context.Summary, context.Definition));
            pdf.Field(text.T("Test.ActualValue"), text.Actual(row.Target, rule.Target, context.Summary, context.Definition), row.Verdict == ProtocolAssertionVerdict.Violation);
            pdf.Field(text.T("Test.TriggerSeconds"), text.Value(row.TriggerSeconds)); pdf.Field(text.T("Test.HoldConfirmation"), text.Value(row.HoldConfirmationSeconds));
            pdf.Field(text.T("Test.Deadline"), text.Value(row.DeadlineSeconds)); pdf.Field(text.T("Test.ObservationSeconds"), text.Value(row.ObservationSeconds));
            if (row.Target is { } target) { pdf.Field(text.T("Test.SampleSeconds"), text.Value(target.SampleSeconds)); pdf.Field(text.T("Test.AgeMilliseconds"), text.Value(target.AgeMilliseconds)); }
            foreach (var source in ProtocolReportText.Sources(row).Distinct()) pdf.Field(text.T(source.Role), ProtocolReportText.Source(source.Source));
            if (!expanded) continue;
            foreach (var sample in ProtocolReportText.Samples(row))
            {
                pdf.Field(text.T(sample.Role), ProtocolReportText.Signal(sample.Sample.Signal));
                pdf.Text($"{text.T("Test.ActualValue")}: {text.Value(sample.Sample.NumericValue)} {sample.Sample.Signal.Unit} / " +
                    $"{text.T("Report.EnumRaw")}: {text.Value(sample.Sample.EnumRawValue)} {sample.Sample.EnumName} / " +
                    $"{text.T("Test.SampleSeconds")}: {text.Value(sample.Sample.SampleSeconds)} / {text.T("Test.AgeMilliseconds")}: {text.Value(sample.Sample.AgeMilliseconds)} / " +
                    $"{text.T("Test.ValidityMilliseconds")}: {text.Value(sample.Sample.DataValidity.Milliseconds)}", 9);
            }
            var (review, failure) = await ProtocolReportEvidence.LoadAsync(context, row).ConfigureAwait(false);
            if (review is null) { pdf.Text(text.T("Report.EvidenceUnavailable") + " / " + failure, 10, true); continue; }
            pdf.Section(text.T("Report.Evidence"));
            pdf.Text(text.F("Test.Review.RangeSummary", text.Value(review.CoreStart), text.Value(review.CoreEnd), text.Value(review.RequestedStart),
                text.Value(review.RequestedEnd), text.Value(review.AvailableStart), text.Value(review.AvailableEnd)), 9);
            if (review.LeadingTruncated) pdf.Text(text.T("Test.Review.LeadingTruncated"), 9, true);
            if (review.TrailingTruncated) pdf.Text(text.T("Test.Review.TrailingTruncated"), 9, true);
            foreach (var warning in review.Warnings) pdf.Text(text.T("Test.Review.Warning." + warning), 9, true);
            foreach (var signal in review.Signals)
            foreach (var window in review.DisplayWindows ?? [new(review.RequestedStart, review.RequestedEnd)])
            {
                context.Token.ThrowIfCancellationRequested();
                var samples = signal.Samples.Where(sample => sample.Seconds >= window.Start && sample.Seconds <= window.End).ToArray();
                if (samples.Length == 0) continue;
                if (review.DisplayWindows is not null) pdf.Text($"{signal.Reference.SignalName}: {text.Value(window.Start)} ~ {text.Value(window.End)} s", 10);
                using var plot = new Plot();
                plot.Font.Set("Microsoft YaHei");
                plot.Axes.Bottom.TickLabelStyle.FontSize = 20; plot.Axes.Left.TickLabelStyle.FontSize = 20;
                plot.Axes.Bottom.Label.FontSize = 20; plot.Axes.Left.Label.FontSize = 20; plot.Axes.Title.Label.FontSize = 24;
                if (signal.HasDecodeFailure)
                {
                    plot.Add.ScatterPoints(samples.Select(sample => (double)sample.Seconds).ToArray(), samples.Select(sample => sample.Value).ToArray(), Color.FromHex("087E8B"));
                    pdf.Text(text.T("Report.InvalidSamples"), 9, true);
                }
                else
                {
                    var display = BuildCurve(signal, samples, window);
                    var line = plot.Add.SignalXY(display.LineTimesArray, display.LineValuesArray);
                    line.ConnectStyle = ConnectStyle.StepHorizontal; line.Color = Color.FromHex("087E8B"); line.LineWidth = 1.5f; line.MarkerSize = 0;
                    if (display.ShowMarkers) plot.Add.ScatterPoints(display.RealTimesArray, display.RealValuesArray, Color.FromHex("087E8B"));
                }
                plot.Title(signal.Reference.SignalName); plot.YLabel(signal.Reference.Unit); plot.XLabel("s");
                plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic { LabelFormatter = value => value.ToString("0.################", CultureInfo.InvariantCulture) };
                plot.Add.VerticalLine((double)row.TriggerSeconds, color: Color.FromHex("7047EB"), width: 1, pattern: LinePattern.Dashed);
                if (row.ObservationSeconds is { } observed) plot.Add.VerticalLine((double)observed, color: Color.FromHex("B91C1C"), width: 1, pattern: LinePattern.Dashed);
                plot.Axes.AutoScale();
                using var image = plot.GetImage(1100, 420);
                using var bitmap = SKBitmap.Decode(image.GetImageBytes());
                pdf.Image(bitmap, 198);
            }
            foreach (var location in review.Locations) pdf.Field(text.T("Report.Source"), ProtocolReportText.Source(location));
            pdf.Text(text.T("Report.KeyFrames"), 12);
            var keySequences = review.Locations.Select(location => location.Recording?.SessionSequence ?? location.RecordNumber).ToHashSet();
            var keyFrames = review.Frames.Where(frame => keySequences.Contains(frame.Source.Recording?.SessionSequence ?? frame.Source.RecordNumber)).Take(20).ToArray();
            foreach (var frame in keyFrames)
                pdf.Text($"{text.Value(frame.Seconds)} s / CAN{(frame.Source.Recording is { } recording ? recording.ChannelIndex + 1 : frame.Frame.Channel)} / " +
                    $"{frame.Frame.Direction} / 0x{frame.Frame.Id:X} / {frame.Frame.Protocol} / {frame.Frame.Kind} / DLC {frame.Frame.DlcCode} / " +
                    $"{string.Join(' ', frame.Frame.Data.Select(value => value.ToString("X2")))} / {ProtocolReportText.Source(frame.Source)}", 8);
            pdf.Text(text.T("Report.RawReferenceNotice"), 9);
        }
        if (context.Reader.AuditCount > 0) pdf.Section(text.T("Report.Audits"));
        await foreach (var row in context.Audits().ConfigureAwait(false))
            pdf.Text($"{context.RuleName(row.RuleId)} / #{row.CandidateNumber} / {text.T("Test.AuditKind." + row.Kind)} ({row.Kind}) / {row.ReasonCode} / {text.Value(row.TriggerSeconds)} ~ {text.Value(row.EndSeconds)} s / {ProtocolReportText.Source(row.TriggerSource)}", 9);
        pdf.Complete();
    }

    internal static ChartDisplaySeries BuildCurve(ProtocolEvidenceSignal signal, IReadOnlyList<ProtocolEvidenceSample> samples, ProtocolEvidenceDisplayWindow window)
    {
        var series = new SignalTimeSeries(signal.Chart!.Series.Signal, samples.Select(sample => (double)sample.Seconds),
            samples.Select(sample => sample.Value), samples.Select(sample => sample.RawValue));
        var source = new ChartSeriesSource(series, signal.Chart.ValueDescriptions);
        return new ChartDisplayDataBuilder().Build([source], new((double)window.Start, (double)window.End, 1100)).Series.Single();
    }

    internal sealed class Pages : IDisposable
    {
        private const float Width = 595, Height = 842, Margin = 38;
        private readonly SKDocument document;
        private readonly FileStream stream;
        private readonly SKTypeface typeface;
        private readonly CancellationToken token;
        private readonly Guid runId;
        private readonly string cultureName;
        private SKCanvas canvas = null!;
        private float y;
        private int page;
        private bool completed;
        public Pages(string path, ProtocolReportContext context)
            : this(path, context.Definition.Name, context.Summary.RunId, context.Text.CultureName, context.ExportedAt, context.Token) { }
        public Pages(string path, string title, Guid runId, string cultureName, DateTimeOffset exportedAt, CancellationToken token)
        {
            this.token = token; this.runId = runId; this.cultureName = cultureName;
            token.ThrowIfCancellationRequested();
            typeface = SKFontManager.Default.MatchFamily("Microsoft YaHei") ?? throw new InvalidDataException("REPORT_FONT_UNAVAILABLE");
            FileStream? opened = null; SKDocument? created = null;
            try
            {
                stream = opened = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                document = created = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata(101) { Title = title, Author = "CAN Data Analysis",
                    Subject = runId.ToString(), Creator = "CAN Data Analysis", Creation = exportedAt.UtcDateTime });
                NewPage();
            }
            catch
            {
                try { created?.Abort(); }
                finally
                {
                    try { created?.Dispose(); }
                    finally { opened?.Dispose(); typeface.Dispose(); }
                }
                throw;
            }
        }
        public void NewPage()
        {
            token.ThrowIfCancellationRequested();
            if (page >= 10000) throw new InvalidDataException("REPORT_PDF_PAGE_LIMIT");
            if (page > 0) document.EndPage();
            canvas = document.BeginPage(Width, Height); canvas.Clear(SKColors.White); page++; y = Margin;
            using var font = new SKFont(typeface, 8); using var paint = new SKPaint { Color = SKColors.Gray, IsAntialias = true };
            canvas.DrawText(runId + " / " + cultureName, Margin, Height - 20, font, paint);
            canvas.DrawText(page.ToString(CultureInfo.InvariantCulture), Width - Margin, Height - 20, font, paint);
        }
        public void Heading(string text, float size) { Ensure(38); Text(text, size); y += 6; }
        public void Section(string text)
        {
            Ensure(90); y += 12; Text(text, 14);
            using var line = new SKPaint { Color = new SKColor(210, 218, 226), StrokeWidth = .7f };
            canvas.DrawLine(Margin, y - 3, Width - Margin, y - 3, line); y += 5;
        }
        public void Field(string label, string value, bool problem = false) => Text(label + ":  " + value, 10, problem);
        public void Text(string text, float size = 10, bool problem = false)
        {
            using var font = new SKFont(typeface, size); using var paint = new SKPaint { Color = problem ? new SKColor(185, 28, 28) : new SKColor(30, 41, 50), IsAntialias = true };
            foreach (var paragraph in text.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
            {
                var elements = System.Globalization.StringInfo.GetTextElementEnumerator(paragraph); var line = "";
                while (elements.MoveNext())
                {
                    token.ThrowIfCancellationRequested(); var part = elements.GetTextElement();
                    if (line.Length > 0 && font.MeasureText(line + part) > Width - 2 * Margin) { Draw(line); line = ""; }
                    line += part;
                }
                Draw(line);
            }
            y += 3;
            void Draw(string line) { Ensure(size * 1.6f); canvas.DrawText(line, Margin, y + size, font, paint); y += size * 1.5f; }
        }
        public void Image(SKBitmap bitmap, float height)
        {
            Ensure(height + 12); canvas.DrawBitmap(bitmap, new SKRect(Margin, y, Width - Margin, y + height)); y += height + 12;
        }
        private void Ensure(float height) { if (y + height > Height - 42) NewPage(); }
        public void Complete() { document.EndPage(); document.Close(); completed = true; }
        public void Dispose()
        {
            try { if (!completed) document.Abort(); }
            finally
            {
                try { document.Dispose(); }
                finally { stream.Dispose(); typeface.Dispose(); }
            }
        }
    }
}
