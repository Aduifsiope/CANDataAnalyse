using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml;
using CanDataAnalyse.Core.ProtocolTesting;

namespace CanDataAnalyse.App.ProtocolTesting;

internal static class ProtocolReportWorkbook
{
    private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private sealed record Row(object?[] Values, bool Problem = false);
    public static async Task WriteAsync(string path, ProtocolReportContext context, int maximumSheetRows = 1_048_576)
    {
        if (maximumSheetRows is < 2 or > 1_048_576) throw new ArgumentOutOfRangeException(nameof(maximumSheetRows));
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var sheets = new List<string>();
        var text = context.Text;
        await Sheet("Report.Overview", ["Report.Field", "Report.Value"], Overview());
        await Sheet("Report.Rules", ["Test.RuleId", "Test.RuleName", "Test.Enabled", "Test.AssertionMode", "Test.Trigger", "Test.Target", "Report.Debounce", "Report.Response", "Report.Hold", "Report.Retrigger", "Test.Preconditions", "Report.Initial", "Report.Satisfaction", "Report.Validity"], Rules());
        await Sheet("Report.RuleSummary", ["Test.RuleId", "Test.RuleName", "Report.StatusCode", "Test.Verdict", "Test.Count.Triggers", "Test.Count.Passed", "Test.Count.Violations", "Test.Count.Indeterminate", "Test.Count.NotApplicable", "Test.Count.Canceled", "Test.Count.Replaced", "Test.Count.Ignored", "Test.Count.Pending"], Summaries());
        await Sheet("Report.Instances", ["Test.RunId", "Test.RuleId", "Test.RuleName", "Test.Instance", "Report.StatusCode", "Test.Verdict", "Report.ReasonCode", "Test.Reason", "Test.TriggerSeconds", "Test.HoldConfirmation", "Test.Deadline", "Test.ObservationSeconds", "Test.ActualResponse", "Test.Target", "Test.ActualValue", "Test.SampleSeconds", "Test.AgeMilliseconds", "Test.ValidityMilliseconds", "Report.Source"], Instances());
        await Sheet("Report.Statistics", ["Report.Category", "Report.StatusCode", "Test.Verdict", "Report.Count"], Statistics());
        await Sheet("Report.Evidence", ["Test.RuleId", "Test.Instance", "Report.Role", "Report.Source", "Report.Recording", "Report.Session", "Test.Review.Sequence", "Test.Review.Volume", "Test.Review.Metadata", "Report.Domain", "Report.Epoch", "Report.Raw", "Report.Zero", "Report.Wraps", "Report.Tick", "Report.Channel", "Report.Direction", "Test.SampleSeconds", "Test.AgeMilliseconds", "Test.ActualValue", "Report.EnumRaw", "Test.ValidityMilliseconds", "Report.Signal"], Evidence());
        await Sheet("Report.Audits", ["Test.RuleId", "Test.RuleName", "Test.Instance", "Report.StatusCode", "Test.Verdict", "Report.ReasonCode", "Test.Reason", "Test.TriggerSeconds", "Test.ObservationSeconds", "Report.Source"], Audits());
        await Sheet("Report.Inputs", ["Report.File", "Report.Hash", "Report.ByteLength", "Report.InputIntegrity"], Inputs());
        await Sheet("Report.Parameters", ["Test.ParameterName", "Test.ParameterType", "Report.Value", "Test.Unit", "Report.Source"], Parameters());
        await Sheet("Report.Conditions", ["Test.RuleId", "Report.Role", "Report.Count", "Report.Signal", "Report.Value", "Test.Tolerance", "Report.Validity", "Test.ValidityMilliseconds"], Conditions());
        await Sheet("Report.ExpandedData", ["Test.RuleId", "Test.Instance", "Report.Category", "Report.Signal", "Test.Review.FrameTime", "Test.ActualValue", "Report.EnumRaw", "Test.Review.CanId", "Report.Channel", "Report.Direction", "Report.Protocol", "Report.Dlc", "Test.Review.Data", "Report.Source", "Report.RangeStart", "Report.RangeEnd", "Report.InputIntegrity"], ExpandedData());
        Write("[Content_Types].xml", writer =>
        {
            writer.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
            Element(writer, "Default", ("Extension", "rels"), ("ContentType", "application/vnd.openxmlformats-package.relationships+xml"));
            Element(writer, "Default", ("Extension", "xml"), ("ContentType", "application/xml"));
            Element(writer, "Override", ("PartName", "/xl/workbook.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"));
            Element(writer, "Override", ("PartName", "/xl/styles.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"));
            for (var i = 1; i <= sheets.Count; i++) Element(writer, "Override", ("PartName", $"/xl/worksheets/sheet{i}.xml"), ("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"));
            writer.WriteEndElement();
        });
        Write("_rels/.rels", writer =>
        {
            writer.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
            Element(writer, "Relationship", ("Id", "rId1"), ("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"), ("Target", "xl/workbook.xml")); writer.WriteEndElement();
        });
        Write("xl/workbook.xml", writer =>
        {
            writer.WriteStartElement("workbook", Ns); writer.WriteStartElement("sheets", Ns);
            for (var i = 0; i < sheets.Count; i++)
            {
                writer.WriteStartElement("sheet", Ns); writer.WriteAttributeString("name", sheets[i]); writer.WriteAttributeString("sheetId", (i + 1).ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("r", "id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships", "rId" + (i + 1)); writer.WriteEndElement();
            }
            writer.WriteEndElement(); writer.WriteEndElement();
        });
        Write("xl/_rels/workbook.xml.rels", writer =>
        {
            writer.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
            for (var i = 1; i <= sheets.Count; i++) Element(writer, "Relationship", ("Id", "rId" + i), ("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"), ("Target", $"worksheets/sheet{i}.xml"));
            Element(writer, "Relationship", ("Id", "styles"), ("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"), ("Target", "styles.xml")); writer.WriteEndElement();
        });
        Write("xl/styles.xml", writer => writer.WriteRaw(Styles));

        async Task Sheet(string key, string[] columns, IAsyncEnumerable<Row> rows)
        {
            XmlWriter? writer = null; var number = 0; var part = 0;
            void Begin()
            {
                sheets.Add(text.T(key) + (part++ == 0 ? "" : "_" + part));
                writer = Writer($"xl/worksheets/sheet{sheets.Count}.xml");
                writer.WriteStartElement("worksheet", Ns); writer.WriteStartElement("sheetViews", Ns); writer.WriteStartElement("sheetView", Ns); writer.WriteAttributeString("workbookViewId", "0");
                writer.WriteStartElement("pane", Ns); writer.WriteAttributeString("ySplit", "1"); writer.WriteAttributeString("topLeftCell", "A2"); writer.WriteAttributeString("state", "frozen"); writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndElement();
                writer.WriteStartElement("cols", Ns);
                for (var i = 1; i <= columns.Length; i++) { writer.WriteStartElement("col", Ns); writer.WriteAttributeString("min", i.ToString()); writer.WriteAttributeString("max", i.ToString()); writer.WriteAttributeString("width", i <= 3 ? "28" : "24"); writer.WriteAttributeString("customWidth", "1"); writer.WriteEndElement(); }
                writer.WriteEndElement(); writer.WriteStartElement("sheetData", Ns); number = 0; WriteRow(columns.Select(text.T).Cast<object?>().ToArray(), 1);
            }
            void End()
            {
                writer!.WriteEndElement(); writer.WriteStartElement("autoFilter", Ns); writer.WriteAttributeString("ref", $"A1:{Column(columns.Length - 1)}{number}"); writer.WriteEndElement(); writer.WriteEndElement(); writer.Dispose();
            }
            void WriteRow(object?[] values, int style)
            {
                context.Token.ThrowIfCancellationRequested(); writer!.WriteStartElement("row", Ns); writer.WriteAttributeString("r", (++number).ToString(CultureInfo.InvariantCulture));
                for (var i = 0; i < values.Length; i++)
                {
                    var value = text.Value(values[i]);
                    if (value.Length > 32767) throw new InvalidDataException("REPORT_EXCEL_CELL_LIMIT");
                    writer.WriteStartElement("c", Ns); writer.WriteAttributeString("r", Column(i) + number); writer.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
                    var numeric = values[i] is decimal or double or long or int && value.Where(char.IsDigit).SkipWhile(character => character == '0').Count() <= 15;
                    if (numeric) writer.WriteElementString("v", Ns, value);
                    else
                    {
                        writer.WriteAttributeString("t", "inlineStr"); writer.WriteStartElement("is", Ns); writer.WriteStartElement("t", Ns);
                        writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve"); writer.WriteString(value); writer.WriteEndElement(); writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            }
            try
            {
                Begin(); await foreach (var row in rows.ConfigureAwait(false)) { if (number == maximumSheetRows) { End(); Begin(); } WriteRow(row.Values, row.Problem ? 2 : 0); }
                End(); writer = null;
            }
            finally { writer?.Dispose(); }
        }
        XmlWriter Writer(string name) => XmlWriter.Create(archive.CreateEntry(name, CompressionLevel.Fastest).Open(), new() { Encoding = new System.Text.UTF8Encoding(false), CloseOutput = true });
        void Write(string name, Action<XmlWriter> content) { using var writer = Writer(name); content(writer); }
        async IAsyncEnumerable<Row> Overview() { foreach (var field in context.Overview()) yield return new([text.T(field.Key), text.Value(field.Value)]); await Task.CompletedTask; }
        async IAsyncEnumerable<Row> Rules()
        {
            foreach (var rule in context.Definition.Rules) yield return new([rule.Id, rule.Name, rule.Enabled, text.T("Test.Assertion." + rule.AssertionMode), text.Condition(rule.Trigger, context.Summary, context.Definition), text.Condition(rule.Target, context.Summary, context.Definition),
                ProtocolReportText.Resolve(rule.HoldMilliseconds, context.Summary, context.Definition)?.Number, ProtocolReportText.Resolve(rule.ResponseMilliseconds, context.Summary, context.Definition)?.Number,
                ProtocolReportText.Resolve(rule.ContinuousMilliseconds, context.Summary, context.Definition)?.Number, rule.RetriggerPolicy?.ToString(),
                rule.Preconditions.Count, rule.InitialCondition.ToString(), rule.ResponseSatisfaction?.ToString(), text.T("Report.Conditions")]);
            await Task.CompletedTask;
        }
        async IAsyncEnumerable<Row> Summaries()
        {
            foreach (var row in context.Summary.Rules) yield return new([row.RuleId, context.RuleName(row.RuleId), row.Verdict.ToString(), text.T("Test.RuleVerdict." + row.Verdict), row.TriggerCount, row.Passed, row.Violations, row.Indeterminate,
                row.NotApplicable, row.CanceledCount, row.ReplacedCount, row.IgnoredCount, row.PendingCount], row.Violations > 0); await Task.CompletedTask;
        }
        async IAsyncEnumerable<Row> Instances()
        {
            await foreach (var row in context.Assertions().ConfigureAwait(false))
            {
                var rule = context.Definition.Rules.First(rule => rule.Id == row.RuleId);
                yield return new([row.RunId, row.RuleId, rule.Name, row.InstanceNumber, row.Verdict.ToString(), text.T("Test.InstanceVerdict." + row.Verdict), row.ReasonCode, text.Reason(row.ReasonCode),
                    row.TriggerSeconds, row.HoldConfirmationSeconds, row.DeadlineSeconds, row.ObservationSeconds, row.ActualResponseMilliseconds, text.Condition(rule.Target, context.Summary, context.Definition),
                    text.Actual(row.Target, rule.Target, context.Summary, context.Definition), row.Target?.SampleSeconds, row.Target?.AgeMilliseconds, row.Target?.DataValidity.Milliseconds,
                    ProtocolReportText.Source(row.TriggerSource)], row.Verdict == ProtocolAssertionVerdict.Violation);
            }
        }
        async IAsyncEnumerable<Row> Statistics()
        {
            foreach (var state in Enum.GetValues<ProtocolAssertionVerdict>())
            {
                long count = 0; await foreach (var row in context.Assertions().ConfigureAwait(false)) if (row.Verdict == state) count++;
                yield return new([text.T("Report.Instances"), state.ToString(), text.T("Test.InstanceVerdict." + state), count]);
            }
            foreach (var kind in Enum.GetValues<ProtocolTriggerAuditKind>())
            {
                long count = 0; await foreach (var row in context.Audits().ConfigureAwait(false)) if (row.Kind == kind) count++;
                yield return new([text.T("Report.Audits"), kind.ToString(), text.T("Test.AuditKind." + kind), count]);
            }
        }
        async IAsyncEnumerable<Row> Evidence()
        {
            await foreach (var row in context.Assertions().ConfigureAwait(false))
            {
                foreach (var item in ProtocolReportText.Sources(row))
                {
                    var source = item.Source; var recorded = source.Recording; var online = source.Online;
                    yield return new([row.RuleId, row.InstanceNumber, text.T(item.Role), ProtocolReportText.Source(source), recorded?.RecordingId ?? online?.RecordingId, recorded?.SessionId ?? online?.SessionId,
                        recorded?.SessionSequence ?? online?.SessionSequence, recorded?.PartIndex, recorded is null ? null : $"{Path.GetFileName(recorded.MetadataPath)}:{recorded.MetadataLine}",
                        recorded?.TimeDomainId ?? online?.TimeDomainId, recorded?.Epoch ?? online?.Epoch, recorded?.RawTimestamp ?? online?.RawTimestamp, recorded?.ZeroRawTimestamp ?? online?.ZeroRawTimestamp,
                        recorded?.WrapCount ?? online?.WrapCount, recorded is null && online is null ? null : $"{recorded?.TickDurationNumerator ?? online?.TickDurationNumerator}/{recorded?.TickDurationDenominator ?? online?.TickDurationDenominator}", recorded?.ChannelIndex ?? online?.ChannelIndex,
                        (recorded?.Direction ?? online?.Direction)?.ToString(), null, null, null, null, null, null]);
                }
                foreach (var item in ProtocolReportText.Samples(row)) yield return new([row.RuleId, row.InstanceNumber, text.T(item.Role), ProtocolReportText.Source(item.Sample.Source), null, null, null, null, null, null, null, null, null, null, null, null, null,
                    item.Sample.SampleSeconds, item.Sample.AgeMilliseconds, item.Sample.NumericValue, item.Sample.EnumRawValue, item.Sample.DataValidity.Milliseconds, ProtocolReportText.Signal(item.Sample.Signal)]);
            }
        }
        async IAsyncEnumerable<Row> Audits() { await foreach (var row in context.Audits().ConfigureAwait(false)) yield return new([row.RuleId, context.RuleName(row.RuleId), row.CandidateNumber, row.Kind.ToString(), text.T("Test.AuditKind." + row.Kind), row.ReasonCode, text.Reason(row.ReasonCode), row.TriggerSeconds, row.ObservationSeconds, ProtocolReportText.Source(row.TriggerSource)]); }
        async IAsyncEnumerable<Row> Inputs() { foreach (var file in context.Summary.InputFiles) yield return new([Path.GetFileName(file.FilePath), file.ContentHash, file.ByteLength, text.T(file.ByteLength is null ? "Report.WholeFile" : "Report.Prefix")]); await Task.CompletedTask; }
        async IAsyncEnumerable<Row> Parameters() { foreach (var parameter in context.Summary.Parameters) yield return new([parameter.Name, parameter.Type.ToString(), parameter.Value.Number is { } number ? text.Value(number) : parameter.Value.Enumeration?.ToString(), parameter.Unit, text.T("Report.ParameterSource." + parameter.Source)]); await Task.CompletedTask; }
        async IAsyncEnumerable<Row> Conditions()
        {
            foreach (var rule in context.Definition.Rules)
            {
                var conditions = new[] { ("Test.Trigger", 1, rule.Trigger), ("Test.Target", 1, rule.Target) }
                    .Concat(rule.Preconditions.Select((condition, index) => ("Test.Preconditions", index + 1, condition)));
                foreach (var (role, index, condition) in conditions)
                    yield return new([rule.Id, text.T(role), index, ProtocolReportText.Signal(condition.Signal), text.Condition(condition, context.Summary, context.Definition),
                        ProtocolReportText.Resolve(condition.Tolerance, context.Summary, context.Definition)?.Number, condition.DataValidity.Mode.ToString(), condition.DataValidity.ManualMilliseconds]);
            }
            await Task.CompletedTask;
        }
        async IAsyncEnumerable<Row> ExpandedData()
        {
            await foreach (var row in context.Assertions().ConfigureAwait(false))
            {
                if (!ProtocolReportEvidence.Expand(context, row)) continue;
                var (review, failure) = await ProtocolReportEvidence.LoadAsync(context, row).ConfigureAwait(false);
                if (review is null) { yield return new([row.RuleId, row.InstanceNumber, text.T("Report.EvidenceUnavailable"), null, null, null, null, null, null, null, null, null, null, null, null, null, failure], true); continue; }
                var warnings = string.Join(" / ", review.Warnings.Select(code => text.T("Test.Review.Warning." + code)));
                if (review.LeadingTruncated) warnings += " / " + text.T("Test.Review.LeadingTruncated");
                if (review.TrailingTruncated) warnings += " / " + text.T("Test.Review.TrailingTruncated");
                foreach (var frame in review.Frames)
                    yield return new([row.RuleId, row.InstanceNumber, text.T("Test.Review.Frames"), null, frame.Seconds, null, null, $"0x{frame.Frame.Id:X}",
                        ChannelIndex(frame), frame.Frame.Direction.ToString(), frame.Frame.Protocol.ToString(), frame.Frame.DlcCode,
                        string.Join(' ', frame.Frame.Data.Select(value => value.ToString("X2"))), ProtocolReportText.Source(frame.Source), review.RequestedStart, review.RequestedEnd, warnings]);
                foreach (var signal in review.Signals)
                foreach (var sample in signal.Samples)
                    yield return new([row.RuleId, row.InstanceNumber, text.T("Test.Review.Curves"), ProtocolReportText.Signal(signal.Reference), sample.Seconds, sample.Value,
                        sample.RawValue, null, null, null, null, null, null, ProtocolReportText.Source(sample.Source), review.RequestedStart, review.RequestedEnd, warnings]);
            }
        }
    }
    private static int? ChannelIndex(ProtocolEvidenceFrame frame) =>
        frame.Source.Recording?.ChannelIndex ?? frame.Source.Online?.ChannelIndex ??
        // Plain ASC/CSV channel labels start at one; recorded frame metadata already stores indices.
        (frame.Frame.Channel is { } channel && channel > 0 ? channel - 1 : null);

    private static void Element(XmlWriter writer, string name, params (string Key, string Value)[] attributes)
    {
        writer.WriteStartElement(name, name == "Relationship" ? "http://schemas.openxmlformats.org/package/2006/relationships" : "http://schemas.openxmlformats.org/package/2006/content-types");
        foreach (var attribute in attributes) writer.WriteAttributeString(attribute.Key, attribute.Value); writer.WriteEndElement();
    }
    private static string Column(int index) { var value = ""; do { value = (char)('A' + index % 26) + value; index = index / 26 - 1; } while (index >= 0); return value; }
    internal const string Styles = """
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><numFmts count="1"><numFmt numFmtId="164" formatCode="0.############################"/></numFmts><fonts count="3"><font><sz val="11"/><name val="Microsoft YaHei"/></font><font><b/><color rgb="FFFFFFFF"/><sz val="11"/><name val="Microsoft YaHei"/></font><font><color rgb="FFB91C1C"/><sz val="11"/><name val="Microsoft YaHei"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF334155"/><bgColor indexed="64"/></patternFill></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf/></cellStyleXfs><cellXfs count="3"><xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"><alignment vertical="top" wrapText="1"/></xf><xf fontId="1" fillId="2" borderId="0" xfId="0" applyFill="1" applyFont="1"><alignment vertical="top" wrapText="1"/></xf><xf numFmtId="164" fontId="2" fillId="0" borderId="0" xfId="0" applyFont="1" applyNumberFormat="1"><alignment vertical="top" wrapText="1"/></xf></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>
        """;
}
