using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using CanDataAnalyse.App.Online;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Core.ProtocolTesting.Storage;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Virtual;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class BmsInjectionReportExporterTests
{
    [Test]
    public async Task SuiteCadencePolicyAndStatisticsAreFrozenReopenedAndExported()
    {
        var policy = new TestInjectionDataAvailability { AllowedPeriodDeviationPercent = 20, ConsecutiveExceededIntervals = 2 };
        await using var input = await Input.Create(availability: policy);
        var quality = input.Run.Execution.Tests.Single().Response!.DataAvailability!;
        Assert.That(quality.AllowedPeriodDeviationPercent, Is.EqualTo(20)); Assert.That(quality.RequiredConsecutiveIntervals, Is.EqualTo(2));
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(input.Run.DirectoryPath);
        Assert.That(reopened.Items.Single().Execution.Response!.DataAvailability, Is.EqualTo(quality));
        Assert.That(reopened.Presentation!.DataAvailabilityRecorded, Is.True);
        Assert.That(reopened.Presentation!.Definition.InjectionSuite!.DataAvailability, Is.EqualTo(policy));
        var result = await new BmsInjectionReportExporter().ExportAsync(input.Export(true, true));
        using var archive = ZipFile.OpenRead(result.Files.Single(file => file.EndsWith(".xlsx")));
        var cells = Cells(archive).ToArray();
        foreach (var title in new[] { "周期延迟容差（%）", "连续超限阈值", "期望报文周期（ms）", "报文周期告警" }) Assert.That(cells, Does.Contain(title));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task AnUnconfiguredDisabledDraftCannotBlockACompletedRunReport(bool originallyEnabled)
    {
        await using var input = await Input.Create(disabledDraft: true, draftEnabled: originallyEnabled);
        Assert.That(input.Run.IsFinalized, Is.True);
        await BmsInjectionOnlineRunService.OpenAsync(input.Run.DirectoryPath);
        var result = await new BmsInjectionReportExporter().ExportAsync(input.Export(true, true));
        using var archive = ZipFile.OpenRead(result.Files.Single(file => file.EndsWith(".xlsx")));
        Assert.That(Cells(archive), Does.Contain(originallyEnabled ? "未选中" : "已禁用"));
        Assert.That(Cells(archive), Does.Contain("未执行"));
    }

    [Test]
    public async Task AllCellVoltagesRemainsOneActionInExecutionHistoryAndReport()
    {
        await using var input = await Input.Create(allCellVoltages: true);
        var execution = input.Run.Execution.Tests.Single().Steps.Single().Execution;
        Assert.That(execution.Request!.Parameter.Id, Is.EqualTo(0xFFFE)); Assert.That(execution.Request.RawValue, Is.EqualTo(2000));
        Assert.That(execution.InjectionConfirmed, Is.True);
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(input.Run.DirectoryPath);
        Assert.That(reopened.Items.Single().Execution.Steps.Single().Execution.Request!.Frame.Data,
            Is.EqualTo(new byte[] { 0xFE, 0xFF, 0xD0, 7, 0, 0, 0, 0 }));
        var result = await new BmsInjectionReportExporter().ExportAsync(input.Export(true, false));
        using var archive = ZipFile.OpenRead(result.Files.Single());
        var sheet = Read(archive.GetEntry("xl/worksheets/sheet3.xml")!);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rows = sheet.Descendants(ns + "row").ToArray(); Assert.That(rows.Length, Is.EqualTo(2), "Only the executed action has step evidence, not 30 cell writes.");
        var values = rows[1].Elements(ns + "c").Select(c => c.Value).ToArray();
        Assert.That(values[5], Is.EqualTo("0xFFFE")); Assert.That(values[6], Is.EqualTo("全部单体电压"));
        Assert.That(values[8], Is.EqualTo("2000")); Assert.That(values[9], Is.EqualTo("mV"));
    }

    [Test]
    public async Task TimingWindowIsPersistedReopenedAndExportedWithItsActualResponse()
    {
        await using var input = await Input.Create(timingWindow: true);
        var response = input.Run.Execution.Tests.Single().Response!;
        Assert.That(response.State, Is.EqualTo(BmsInjectionResponseState.Passed));
        Assert.That(response.WindowStartSeconds, Is.EqualTo(0.08m));
        Assert.That(response.DeadlineSeconds, Is.EqualTo(0.12m));
        Assert.That(response.ResponseMilliseconds, Is.EqualTo(100m));
        var reopened = await BmsInjectionOnlineRunService.OpenAsync(input.Run.DirectoryPath);
        Assert.That(JsonSerializer.Serialize(reopened.Items.Single().Execution.Response, BmsInjectionResultJson.Options),
            Is.EqualTo(JsonSerializer.Serialize(response, BmsInjectionResultJson.Options)));
        var result = await new BmsInjectionReportExporter().ExportAsync(input.Export(true, false));
        using var archive = ZipFile.OpenRead(result.Files.Single());
        var sheet = Read(archive.GetEntry("xl/worksheets/sheet5.xml")!);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rows = sheet.Descendants(ns + "row").ToArray();
        var headers = rows[0].Elements(ns + "c").Select(c => c.Value).ToArray();
        var values = rows[1].Elements(ns + "c").Select(c => c.Value).ToArray();
        Assert.That(values[Array.IndexOf(headers, "误差时间（ms）")], Is.EqualTo("20"));
        Assert.That(values[Array.IndexOf(headers, "实际响应时长（ms）")], Is.EqualTo("100"));
        Assert.That(values[Array.IndexOf(headers, "允许窗口起点（s）")], Is.EqualTo("0.08"));
    }

    [Test]
    public async Task ReportsUseFrozenPhysicalValuesOverridesAndLiteralNamesWithoutAnyDevice()
    {
        await using var input = await Input.Create();
        var before = await File.ReadAllBytesAsync(Path.Combine(input.Run.DirectoryPath, "injection-completion.json"));
        await input.Disconnect();
        var result = await new BmsInjectionReportExporter().ExportAsync(input.Export(true, true));
        using var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(result.DirectoryPath, "report.json")));
        Assert.That(result.RunId, Is.EqualTo(input.Run.RunId));
        Assert.That(manifest.RootElement.GetProperty("ContainsExpandedCurves").GetBoolean(), Is.False);
        Assert.That(manifest.RootElement.GetProperty("SourceFiles").TryGetProperty("case.source.json", out _), Is.True);
        Assert.That(manifest.RootElement.GetProperty("Reports").EnumerateObject().Count(), Is.EqualTo(2));
        Assert.That(await File.ReadAllBytesAsync(Path.Combine(input.Run.DirectoryPath, "injection-completion.json")), Is.EqualTo(before));
        using var archive = ZipFile.OpenRead(result.Files.Single(file => file.EndsWith(".xlsx")));
        var cells = Cells(archive).ToArray();
        foreach (var expected in new[] { "13", "2000", "3600", "mV", "运行覆盖", "未选中", "已禁用", "=2+2", "1234567890123456", "未配置周期，默认 100 ms" })
            Assert.That(cells, Does.Contain(expected));
        Assert.That(archive.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/")).Select(Read).SelectMany(xml => xml.Descendants().Where(element => element.Name.LocalName == "f")), Is.Empty);
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-injection-reports", "sample"); Directory.CreateDirectory(output);
        foreach (var file in Directory.GetFiles(result.DirectoryPath)) File.Copy(file, Path.Combine(output, Path.GetFileName(file)), true);
    }

    [Test]
    public async Task SuccessfulBmsReplyAndSdkFailureRemainSeparateInTheReport()
    {
        await using var input = await Input.Create(sdkFailure: true);
        var step = input.Run.Execution.Tests.Single().Steps.Single().Execution;
        Assert.That(step.InjectionConfirmed, Is.True); Assert.That(step.SendResult!.Succeeded, Is.False);
        var result = await new BmsInjectionReportExporter().ExportAsync(input.Export(true, true));
        using var archive = ZipFile.OpenRead(result.Files.Single(file => file.EndsWith(".xlsx")));
        var table = Read(archive.GetEntry("xl/worksheets/sheet3.xml")!);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var row = table.Descendants(ns + "row").Skip(1).First();
        var values = row.Elements(ns + "c").Select(cell => cell.Value).ToArray();
        Assert.That(values[12], Is.EqualTo("是")); Assert.That(values[13], Is.EqualTo("失败"));
        Assert.That(row.Elements(ns + "c").All(cell => (string?)cell.Attribute("s") == "2"), Is.True);
        var summary = Read(archive.GetEntry("xl/worksheets/sheet1.xml")!);
        Assert.That(summary.Root!.Value, Does.Not.Contain("总体判定通过"));
        var reason = summary.Descendants(ns + "row").Single(value => value.Elements(ns + "c").First().Value == "执行结束原因");
        Assert.That(reason.Elements(ns + "c").Last().Value, Does.Contain("发送调用失败"));
        var output = Path.Combine(ProtocolTestWindowTests.RepositoryRoot(), "outputs", "m26-injection-reports"); Directory.CreateDirectory(output);
        File.Copy(result.Files.Single(file => file.EndsWith(".pdf")), Path.Combine(output, "sdk-failure.pdf"), true);
    }

    [Test]
    public async Task EnumPreparationAndBusinessEvidenceUseTheFrozenDbcLabels()
    {
        await using var input = await Input.Create(enumPreparation: true);
        Assert.That(input.Run.Execution.Tests.Single().PreparationChecks.Single().State, Is.EqualTo(BmsInjectionPreparationState.Passed));
        var result = await new BmsInjectionReportExporter().ExportAsync(input.Export(true, false));
        using var archive = ZipFile.OpenRead(result.Files.Single());
        var preparation = Read(archive.GetEntry("xl/worksheets/sheet4.xml")!).Root!.Value;
        var response = Read(archive.GetEntry("xl/worksheets/sheet5.xml")!).Root!.Value;
        Assert.That(preparation, Does.Contain("ON (5)"));
        Assert.That(preparation, Does.Contain("条件满足"));
        Assert.That(response, Does.Contain("ON (5)"));
        Assert.That(response, Does.Contain("通过"));
    }

    [TestCase("case.original.json")]
    [TestCase("case.source.json")]
    [TestCase("case.snapshot.json")]
    [TestCase("dbc.snapshot.dbc")]
    [TestCase("injection-items.jsonl")]
    public async Task DamagedSavedInputsAreRejectedBeforeCreatingReports(string file)
    {
        await using var input = await Input.Create();
        await File.AppendAllTextAsync(Path.Combine(input.Run.DirectoryPath, file), "tampered");
        Assert.ThrowsAsync<InvalidDataException>(async () => await new BmsInjectionReportExporter().ExportAsync(input.Export(true, false)));
        Assert.That(Directory.Exists(input.Parent), Is.False);
    }

    [Test]
    public async Task UnfinishedResultsAndNoFormatsCannotPublishReports()
    {
        await using var input = await Input.Create();
        Assert.ThrowsAsync<InvalidDataException>(async () => await new BmsInjectionReportExporter().ExportAsync(input.Export(false, false)));
        File.Delete(Path.Combine(input.Run.DirectoryPath, "injection-completion.json"));
        Assert.ThrowsAsync<InvalidDataException>(async () => await new BmsInjectionReportExporter().ExportAsync(input.Export(true, false)));
        Assert.That(Directory.Exists(input.Parent), Is.False);
    }

    [Test]
    public async Task CancellationAfterExcelCreationLeavesNoPartialReport()
    {
        await using var input = await Input.Create(); using var stop = new CancellationTokenSource();
        Assert.ThrowsAsync<OperationCanceledException>(async () => await new BmsInjectionReportExporter().ExportAsync(input.Export(true, true), stop.Token,
            new CancelProgress(stop)));
        Assert.That(Directory.GetFileSystemEntries(input.Parent), Is.Empty);
    }

    [Test]
    public async Task RepeatedExportsUseNewDirectoriesAndSplitLongTablesWithoutLosingRows()
    {
        await using var input = await Input.Create();
        var request = input.Export(true, false) with { WorkbookRowLimit = 4 };
        var first = await new BmsInjectionReportExporter().ExportAsync(request);
        var bytes = await File.ReadAllBytesAsync(first.Files.Single());
        var second = await new BmsInjectionReportExporter().ExportAsync(request);
        Assert.That(second.DirectoryPath, Is.EqualTo(first.DirectoryPath + "_01"));
        Assert.That(await File.ReadAllBytesAsync(first.Files.Single()), Is.EqualTo(bytes));
        using var archive = ZipFile.OpenRead(second.Files.Single());
        foreach (var sheet in archive.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/")))
            Assert.That(Read(sheet).Descendants().Count(element => element.Name.LocalName == "row"), Is.LessThanOrEqualTo(4));
        Assert.That(Cells(archive), Does.Contain("输入追溯").Or.Contain("设备相对秒仅在同一时间域/纪元内比较；SDK 提交保留独立主机采集时刻，不伪造共同时间轴。"));
        Assert.That(Directory.GetDirectories(input.Parent, ".injection-report-*"), Is.Empty);
    }

    private static XDocument Read(ZipArchiveEntry entry) { using var stream = entry.Open(); return XDocument.Load(stream); }
    private static IEnumerable<string> Cells(ZipArchive archive) => archive.Entries.Where(entry => entry.FullName.StartsWith("xl/worksheets/"))
        .Select(Read).SelectMany(xml => xml.Descendants().Where(element => element.Name.LocalName is "t" or "v").Select(element => element.Value));
    private sealed class CancelProgress(CancellationTokenSource stop) : IProgress<string>
    { public void Report(string message) { if (message == "Excel 已生成") stop.Cancel(); } }

    private sealed class Input : IAsyncDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "injection-report-" + Guid.NewGuid().ToString("N"));
        internal string Parent => Path.Combine(Root, "reports");
        internal StoredBmsInjectionRun Run { get; private set; } = null!;
        private OnlineCanCompositionRoot composition = null!;
        internal BmsInjectionReportRequest Export(bool excel, bool pdf) => new(Run.DirectoryPath, Parent, "注入工程报告", excel, pdf);
        internal async Task Disconnect() => await composition.DisposeAsync();
        internal static async Task<Input> Create(bool sdkFailure = false, bool enumPreparation = false, bool timingWindow = false, bool allCellVoltages = false, bool disabledDraft = false, bool draftEnabled = false, TestInjectionDataAvailability? availability = null)
        {
            var input = new Input(); Directory.CreateDirectory(input.Root);
            try
            {
                var dbc = Path.Combine(input.Root, "input.dbc");
                await File.WriteAllTextAsync(dbc, "BO_ 256 Status: 1 ECU\n SG_ Fault : 0|8@1+ (2,3) [0|513] \"V\" ECU\n" +
                    (enumPreparation ? "VAL_ 256 Fault 5 \"ON\";\n" : ""));
                var step = new TestInjectionStep { ParameterId = allCellVoltages ? BmsInjectionRequest.SetAllCellVoltagesCommandId : (ushort)0x0101, Value = new() { Parameter = "测试电压" } };
                var item = new TestInjectionDefinition { Name = "=2+2", Steps = [step], Response = new() { TriggerStepId = step.Id,
                    ResponseMilliseconds = TestOperand.Numeric(100), Target = new() { Signal = new(256, CanFrameFormat.Standard, null, "Status", "Fault", "V"), Value = TestOperand.Numeric(13) } } };
                if (timingWindow) item = item with { Response = item.Response with { UseTimingTolerance = true, TimingToleranceMilliseconds = 20 } };
                if (enumPreparation)
                {
                    var condition = item.Response.Target with { Value = TestOperand.Enum(5, "ON") };
                    item = item with { Preparation = [step with { Id = Guid.NewGuid() }], PreparationConditions = [condition], Response = item.Response with { Target = condition } };
                }
                var otherStep = step with { Id = Guid.NewGuid() };
                var other = item with { Id = Guid.NewGuid(), Name = "未选择的用例", Preparation = [], PreparationConditions = [], Steps = [otherStep],
                    Response = item.Response with { Id = Guid.NewGuid(), TriggerStepId = otherStep.Id } };
                var disabled = new TestInjectionDefinition { Name = "禁用用例", Enabled = false };
                if (disabledDraft) disabled = disabled with { Enabled = draftEnabled,
                    Steps = [new() { ParameterId = 0, Value = new() { Parameter = "尚未声明" }, DelayAfterPreviousMilliseconds = TestOperand.Reference("尚未声明的间隔") }],
                    Response = new() { Target = new() { Value = TestOperand.Reference("尚未声明的期望") },
                        UseTimingTolerance = true, TimingToleranceMilliseconds = double.MaxValue } };
                var definition = new TestCaseDefinition { FormatVersion = TestCaseDefinition.InjectionFormatVersion, Name = "注入报告虚拟样本", Dbc = new("input.dbc", TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(dbc))),
                    Parameters = [new() { Name = "精度追溯", Type = TestParameterType.Number, DefaultValue = TestOperand.Numeric(1234567890123456d) }],
                    InjectionSuite = new() { Parameters = [new() { Name = "测试电压", Unit = "mV", DefaultValue = 3600m }], Tests = [item, other, disabled], DataAvailability = availability ?? new() } };
                var source = Path.Combine(input.Root, "source.cantest.json"); await File.WriteAllBytesAsync(source, TestCaseSerializer.Serialize(definition));
                var timestamp = CanDeviceTimestampCapability.CreateCounter(true, false, 1, 1000, 32, CanDeviceTimestampScope.Device, CanDeviceTimestampResetBehavior.DeviceOpen);
                var capability = new CanDeviceCapabilities(2, CanProtocolCapabilities.ClassicCan, new HashSet<CanChannelMode> { CanChannelMode.Normal }, CanBitrateCapabilities.Fixed([500000]), timestamp);
                var scenario = new VirtualDeviceScenario("report-device", capability);
                if (sdkFailure) { scenario.SetSendResult(0, CanOperationResult.Failure(CanDeviceErrorCode.SendFailed, "SDK failed after reply", isRecoverable: true)); scenario.SetSendDelay(0, TimeSpan.FromMilliseconds(100)); }
                input.composition = OnlineCanCompositionRoot.Create([new VirtualCanDeviceProvider(scenario)], clock: scenario.Clock);
                var workspace = input.composition.Workspace;
                Assert.That((await workspace.ConnectAsync((await workspace.EnumerateAsync()).Single())).Succeeded, Is.True);
                Assert.That((await workspace.ConfigureAndStartChannelAsync(new(0, CanProtocolType.ClassicCan, 500000, null, CanChannelMode.Normal))).Succeeded, Is.True);
                scenario.SendSubmitted = (send, _) =>
                {
                    var bytes = send.Frame.Data.ToArray(); bytes[6] = 0;
                    if (timingWindow)
                    {
                        scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [0]).WithDeviceTimestamp(0),
                            CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0),
                            CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(100)]);
                        return;
                    }
                    scenario.EnqueueReceiveBatch(0, [CanDeviceFrame.CreateClassicDataFrame(256, CanFrameFormat.Standard, [5]).WithDeviceTimestamp(0),
                        CanDeviceFrame.CreateClassicDataFrame(BmsInjectionRequest.ReplyCanId, CanFrameFormat.Extended, bytes).WithDeviceTimestamp(0)]);
                };
                input.Run = await BmsInjectionOnlineRunService.RunAsync(workspace, new(definition, dbc, Path.Combine(input.Root, "result"), workspace.ActiveSession!.SessionId, 0)
                { SelectedTestIds = [item.Id], SourceCase = new(source, TestCaseSerializer.ContentHash(await File.ReadAllBytesAsync(source))),
                    InjectionOverrides = new Dictionary<string, decimal> { ["测试电压"] = 2000m }, RecordingOptions = new(Path.Combine(input.Root, "evidence.asc"), MinimumFreeBytes: 0) });
                Assert.That(input.Run.IsFinalized, Is.True, input.Run.ErrorCode);
                return input;
            }
            catch { await input.DisposeAsync(); throw; }
        }
        public async ValueTask DisposeAsync() { if (composition is not null) await composition.DisposeAsync(); if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
}
