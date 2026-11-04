using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using CanDataAnalyse.App.Localization;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Session;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class ProtocolM25ReviewRegressionTests
{
    [TestCase("passed", 6)]
    [TestCase("passed-at-deadline", 11)]
    [TestCase("unknown", 11)]
    [TestCase("stopped", 4)]
    public async Task ResponseEvidenceKeepsTheWholeDecisionDespiteAnEarlierGap(string outcome, int expectedEnd)
    {
        await using var input = await CreateResponseAsync(outcome);
        Assert.That(input.Assertion.EvidenceGapSeconds, Is.EqualTo(1));
        Assert.That(input.Assertion.ObservationSeconds, Is.EqualTo(expectedEnd));
        Assert.That(input.Assertion.DeadlineSeconds, Is.EqualTo(11));
        Assert.That(input.Assertion.ReasonCode, Is.EqualTo(outcome switch
        {
            "passed" or "passed-at-deadline" => "RESPONSE_EXPECTED_RECEIVED", "unknown" => "RESPONSE_EVIDENCE_GAP", _ => "RESPONSE_CANCELED"
        }));
        var review = await ProtocolEvidenceReviewer.LoadAsync(input.Request() with { BeforeMilliseconds = 0, AfterMilliseconds = 0 });
        Assert.That(review.CoreStart, Is.EqualTo(1));
        Assert.That(review.CoreEnd, Is.EqualTo(expectedEnd));
        Assert.That(review.RequestedEnd, Is.EqualTo(expectedEnd));
        Assert.That(review.Frames.Any(frame => frame.Seconds == expectedEnd), Is.True);
        if (outcome == "stopped") return;

        var report = await new ProtocolReportExporter().ExportAsync(new(input.Saved.DirectoryPath,
            Path.Combine(input.Root, "reports"), outcome, AppLanguage.English, true, true, IncludePassedEvidence: true));
        var rows = SheetRows(report.Files.Single(path => path.EndsWith(".xlsx", StringComparison.Ordinal)), 11);
        var frameRows = rows.Where(row => row.GetValueOrDefault("H") == "0x100" || row.GetValueOrDefault("H") == "0x101").ToArray();
        Assert.That(frameRows.Any(row => row.GetValueOrDefault("E") == expectedEnd.ToString()), Is.True,
            "The report must include the response/deadline frame, not stop at the early gap plus context.");
        Assert.That(frameRows.All(row => row["P"] == (expectedEnd + 5).ToString()), Is.True);
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m25-review-1", outcome);
        Directory.CreateDirectory(output);
        foreach (var file in Directory.GetFiles(report.DirectoryPath)) File.Copy(file, Path.Combine(output, Path.GetFileName(file)), true);
    }

    [TestCase(false, 1)]
    [TestCase(false, 2)]
    [TestCase(true, 1)]
    [TestCase(true, 2)]
    [TestCase(true, null)]
    public async Task PlainLogReportConvertsSourceChannelsToZeroBasedIndices(bool csv, int? channel)
    {
        var root = Path.Combine(Path.GetTempPath(), "m25-channel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbc = Path.Combine(root, "input.dbc");
            await File.WriteAllTextAsync(dbc, Dbc);
            var log = Path.Combine(root, csv ? "input.csv" : "input.asc");
            await File.WriteAllTextAsync(log, csv
                ? $"time,id,dlc,data,channel,direction\n0,100,1,00,{channel},Tx\n1,100,1,01,{channel},Tx\n1,101,1,00,{channel},Tx\n"
                : $"base hex timestamps absolute\n0 {channel} 100 Tx d 1 00\n1 {channel} 100 Tx d 1 01\n1 {channel} 101 Tx d 1 00\n");
            var template = csv ? new CsvTemplate("Channels", CsvFileEncoding.Utf8, ",", 1,
                new(1, 2, 3, 4, Channel: channel is null ? null : 5, Direction: 6), CsvTimestampFormat.RelativeNumber,
                CsvCanIdFormat.Hexadecimal, CsvDlcFormat.DecimalOrHexadecimal, CsvDataFormat.SingleColumnHexBytes) : null;
            var definition = Definition(dbc) with { Rules = [Definition(dbc).Rules[0] with
                { AssertionMode = TestAssertionMode.ImmediateState, ResponseMilliseconds = null, ResponseSatisfaction = null, RetriggerPolicy = null }] };
            var saved = await new OfflineProtocolTestService().RunToStoreAsync(definition, dbc, new(log, template), Path.Combine(root, "results"));
            var report = await new ProtocolReportExporter().ExportAsync(new(saved.DirectoryPath, Path.Combine(root, "reports"),
                "channels", AppLanguage.English, true, false));
            AssertChannels(report.Files.Single(), channel is { } source ? (source - 1).ToString() : "--");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RecordedChannelIndicesAreNotDecrementedAgain(bool online)
    {
        await using var input = await ProtocolEvidenceReviewTests.Input.CreateAsync(false);
        var saved = online ? input.Saved : await new OfflineProtocolTestService().RunToStoreAsync(
            input.Definition with { EvidenceBeforeMilliseconds = 5000, EvidenceAfterMilliseconds = 5000 }, Path.Combine(input.Root, "input.dbc"),
            new(input.Saved.Summary.InputFiles.First(file => file.FilePath.EndsWith(".asc", StringComparison.Ordinal)).FilePath), Path.Combine(input.Root, "offline"));
        var report = await new ProtocolReportExporter().ExportAsync(new(saved.DirectoryPath, Path.Combine(input.Root, "reports"),
            "channels", AppLanguage.English, true, false));
        var rows = SheetRows(report.Files.Single(), 11).Where(row => row.GetValueOrDefault("H") == "0x100" && row["B"] == "1").ToArray();
        Assert.That(rows, Has.Length.EqualTo(4));
        Assert.That(rows.Select(row => row["I"]), Is.EqualTo(new[] { "0", "0", "0", "1" }));
    }

    private static void AssertChannels(string workbook, string expected)
    {
        var rows = SheetRows(workbook, 11);
        Assert.That(rows.First()["I"], Is.EqualTo("Channel Index (zero-based)"));
        var frames = rows.Where(row => row.GetValueOrDefault("H") is "0x100" or "0x101").ToArray();
        Assert.That(frames, Has.Length.EqualTo(2));
        Assert.That(frames.Select(row => row["I"]), Has.All.EqualTo(expected));
    }

    private static Dictionary<string, string>[] SheetRows(string workbook, int sheet)
    {
        using var archive = ZipFile.OpenRead(workbook);
        using var stream = archive.GetEntry($"xl/worksheets/sheet{sheet}.xml")!.Open();
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        return XDocument.Load(stream).Descendants(ns + "row").Select(row => row.Elements(ns + "c").ToDictionary(
            cell => new string(cell.Attribute("r")!.Value.TakeWhile(char.IsLetter).ToArray()),
            cell => cell.Descendants(ns + "t").FirstOrDefault()?.Value ?? cell.Element(ns + "v")?.Value ?? "")).ToArray();
    }

    private const string Dbc = "BO_ 256 Trigger: 1 ECU\n SG_ A : 0|8@1+ (1,0) [0|1] \"\" ECU\n" +
        "BO_ 257 Target: 1 ECU\n SG_ B : 0|8@1+ (1,0) [0|1] \"\" ECU\n";

    private static TestCaseDefinition Definition(string dbc) => new()
    {
        Name = "Response evidence", Dbc = new("input.dbc", TestCaseSerializer.ContentHash(File.ReadAllBytes(dbc))),
        Rules = [new()
        {
            Name = "Unknown target then response", AssertionMode = TestAssertionMode.TimedResponse,
            ResponseMilliseconds = TestOperand.Numeric(10000), ResponseSatisfaction = TestResponseSatisfaction.ReceiveExpectedValue,
            RetriggerPolicy = TestRetriggerPolicy.Independent,
            Trigger = new() { Signal = new(256, CanFrameFormat.Standard, null, "Trigger", "A", ""), Value = TestOperand.Numeric(1),
                DataValidity = new() { Mode = TestDataValidityMode.Manual, ManualMilliseconds = 20000 } },
            Target = new() { Signal = new(257, CanFrameFormat.Standard, null, "Target", "B", ""), Value = TestOperand.Numeric(1) }
        }]
    };

    private static async Task<ProtocolEvidenceReviewTests.Input> CreateResponseAsync(string outcome)
    {
        var root = Path.Combine(Path.GetTempPath(), "m25-response-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "input.dbc"); await File.WriteAllTextAsync(path, Dbc);
        var capabilities = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan, new HashSet<CanChannelMode> { CanChannelMode.Normal },
            CanBitrateCapabilities.Fixed([500_000]), CanDeviceTimestampCapability.CreateCounter(true, false, 1, 1000, 32,
                CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen));
        var scenario = new VirtualDeviceScenario("response evidence device", capabilities);
        var composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], clock: scenario.Clock);
        var coordinator = new OnlineProtocolTestCoordinator(composition.Workspace);
        try
        {
            var workspace = composition.Workspace;
            await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single());
            await workspace.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan, 500_000, null, CanChannelMode.Normal));
            var definition = Definition(path);
            var run = await coordinator.StartAsync(new(definition, path, Path.Combine(root, "result"), workspace.ActiveSession!.SessionId, 0)
                { RecordingOptions = new(Path.Combine(root, "evidence.asc"), MinimumFreeBytes: 0), NoFramesTimeout = TimeSpan.FromSeconds(30) });
            var batch = new List<CanDeviceFrame> { Frame(0, 256, 0), Frame(1000, 256, 1) };
            batch.AddRange(outcome switch
            {
                "passed" => [Frame(6000, 257, 1), Frame(6001, 256, 1)],
                "passed-at-deadline" => [Frame(11000, 257, 1), Frame(11001, 256, 1)],
                "unknown" => [Frame(6000, 256, 1), Frame(11000, 256, 1), Frame(11001, 256, 1)],
                _ => new[] { Frame(4000, 256, 1) }
            });
            scenario.EnqueueReceiveBatch(0, batch);
            await ProtocolEvidenceReviewTests.Until(() => run.GetSnapshot().Execution!.AcceptedRecords == batch.Count);
            var saved = await run.StopAsync();
            await using var reader = await ProtocolRunResultReader.OpenAsync(saved.DirectoryPath);
            var assertion = (await reader.ReadAssertionsPageAsync(0, 10)).Entries.Single();
            return new(root, scenario, composition, coordinator, saved, reader.Definition, assertion);
        }
        catch
        {
            await coordinator.DisposeAsync(); await composition.DisposeAsync(); Directory.Delete(root, true); throw;
        }
    }

    private static CanDeviceFrame Frame(ulong raw, uint id, byte value) => CanDeviceFrame.CreateClassicDataFrame(id, CanFrameFormat.Standard, [value], raw);
}
