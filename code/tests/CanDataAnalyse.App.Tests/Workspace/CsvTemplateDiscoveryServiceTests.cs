using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using CanDataAnalyse.App.CsvTemplates;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.CsvTemplates;

namespace CanDataAnalyse.App.Tests.Workspace;

public sealed class CsvTemplateDiscoveryServiceTests
{
    private string _directory = null!;
    private string _csvPath = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(
            TestContext.CurrentContext.WorkDirectory,
            $"templates-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _csvPath = Path.Combine(_directory, "sample.csv");
        File.WriteAllText(
            _csvPath,
            "time,id,dlc,data\n0,123,1,11\n1,124,1,22\n",
            new UTF8Encoding(false));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Test]
    public async Task SelectsUniqueMatchingTemplateAndSkipsBrokenTemplate()
    {
        SaveTemplate("valid.cantemplate", RelativeTemplate("valid"));
        File.WriteAllText(
            Path.Combine(_directory, "broken.cantemplate"),
            "{broken",
            new UTF8Encoding(false));
        var service = CreateService();

        var result = await service.DiscoverAsync(_csvPath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Matched));
            Assert.That(result.SelectedCandidate?.TemplateName, Is.EqualTo("valid"));
            Assert.That(result.Candidates, Has.Count.EqualTo(2));
            Assert.That(
                result.Candidates.Single(candidate => candidate.TemplateName == "broken")
                    .FailureReason,
                Is.Not.Empty);
        });
    }

    [Test]
    public async Task EqualTopCandidatesRequireUserChoice()
    {
        SaveTemplate("one.cantemplate", RelativeTemplate("one"));
        SaveTemplate("two.cantemplate", RelativeTemplate("two"));
        var service = CreateService();

        var result = await service.DiscoverAsync(_csvPath);

        Assert.Multiple(() =>
        {
            Assert.That(
                result.Status,
                Is.EqualTo(CsvTemplateDiscoveryStatus.ChoiceRequired));
            Assert.That(result.TiedCandidates, Has.Count.EqualTo(2));
            Assert.That(result.SelectedCandidate, Is.Null);
        });
    }

    [Test]
    public async Task ReturnsNoMatchWhenNoTemplatePassesThreshold()
    {
        SaveTemplate(
            "wrong.cantemplate",
            RelativeTemplate("wrong") with { Delimiter = ";" });
        var service = CreateService();

        var result = await service.DiscoverAsync(_csvPath);

        Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.NoMatch));
    }

    [Test]
    public async Task CancellationReturnsCanceled()
    {
        SaveTemplate("valid.cantemplate", RelativeTemplate("valid"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var service = CreateService();

        var result = await service.DiscoverAsync(
            _csvPath,
            cancellationToken: cancellation.Token);

        Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Canceled));
    }

    [Test]
    public async Task DiscoversConfiguredTwentyOneColumnUsbCanDialect()
    {
        File.WriteAllText(
            _csvPath,
            """
            WRITE_TIME,GROUP_ID,DEVICE_TYPE,DEVICE_ID,CHANNEL_ID,CAN/CANFD,CAN_FD_FLAG,TX/RX,TX_TYPE,RX_TIMESTAMP,SYS_MS,RESERVED,PAD(HEX),MAKE_CAN_ID(HEX),FORMAT,FRAME_TYPE,DLC,__PAD,__RES0,__RES1,DATA(HEX)
            [2026-06-30 16:12:20.484],4,USBCAN-II,0,0,can,not_fd,Rx,not_Tx,547117100,[16:12:20.484],1,3a002d01e00249,0xc10ffd1,extend,data,8,0,0,0,3a 00 2d 01 e0 02 49 27
            [2026-06-30 16:12:20.486],4,USBCAN-II,0,0,can,not_fd,Rx,not_Tx,547119100,[16:12:20.486],1,e002c11304d5bf,0xc11ffd1,extend,data,8,0,0,0,e0 02 c1 13 04 d5 bf fb
            """,
            new UTF8Encoding(false));
        SaveTemplate("usbcan.cantemplate", UsbCanTemplate());
        var service = CreateService();

        var result = await service.DiscoverAsync(_csvPath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Matched));
            Assert.That(result.SelectedCandidate?.TemplateName, Is.EqualTo("USBCAN-II"));
            Assert.That(result.SelectedCandidate?.Match?.SuccessfulRows, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task DiscoversEightColumnUsbCanToolDialectWithGbkAndHexSuffix()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(
            _csvPath,
            """
            序号,传输方向,时间标识,ID(HEX),帧格式,帧类型,数据长度,数据(HEX)
            0,接收,7159.7841,00000330 H,标准帧,数据帧,8,05 0A 00 00 04 D6 00 00
            1,接收,7159.9841,00000332 H,标准帧,数据帧,8,00 00 B1 00 00 00 00 00
            """,
            Encoding.GetEncoding(54936));
        SaveTemplate("usbcan-tool.cantemplate", UsbCanToolEightColumnTemplate());

        var result = await CreateService().DiscoverAsync(_csvPath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Matched));
            Assert.That(result.SelectedCandidate?.TemplateName, Is.EqualTo("USB-CAN Tool 8列导出"));
            Assert.That(result.SelectedCandidate?.Match?.SuccessfulRows, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task MissingCsvReturnsNoMatchInsteadOfFaultingUiTask()
    {
        SaveTemplate("valid.cantemplate", RelativeTemplate("valid"));
        File.Delete(_csvPath);
        var service = CreateService();

        var result = await service.DiscoverAsync(_csvPath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.NoMatch));
            Assert.That(result.Candidates, Has.Count.EqualTo(1));
            Assert.That(result.Candidates[0].FailureReason, Is.Not.Empty);
        });
    }

    [Test]
    public async Task UndecodableCsvReturnsExplicitFailureInsteadOfFaultingUiTask()
    {
        SaveTemplate("valid.cantemplate", RelativeTemplate("valid"));
        File.WriteAllBytes(
            _csvPath,
            new byte[] { 0xFF, 0xFE, 0x00, 0x00, 0x41 });
        var service = CreateService();

        var result = await service.DiscoverAsync(_csvPath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.NoMatch));
            Assert.That(result.Candidates, Has.Count.EqualTo(1));
            Assert.That(
                result.Candidates[0].FailureKind,
                Is.EqualTo(CsvTemplateCandidateFailureKind.CsvFileUnreadable));
            Assert.That(result.Candidates[0].FailureReason, Is.Not.Empty);
        });
    }

    [Test]
    public async Task UnavailableTemplateDirectoryReturnsNoMatch()
    {
        var service = new CsvTemplateDiscoveryService(
            new CsvTemplateLibrary(_csvPath));

        var result = await service.DiscoverAsync(_csvPath);

        Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.NoMatch));
    }

    [Test]
    public async Task HigherSuccessRateWinsRegardlessOfFileNameOrder()
    {
        WriteKindCsv(
            Enumerable.Repeat("data", 95)
                .Concat(Enumerable.Repeat("special", 5)));
        SaveTemplate(
            "a-lower.cantemplate",
            KindTemplate("lower", ["data"]));
        SaveTemplate(
            "z-higher.cantemplate",
            KindTemplate("higher", ["data", "special"]));

        var result = await CreateService().DiscoverAsync(_csvPath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Matched));
            Assert.That(result.SelectedCandidate?.TemplateName, Is.EqualTo("higher"));
            Assert.That(result.SelectedCandidate?.Match?.SuccessRate, Is.EqualTo(1d));
        });
    }

    [Test]
    public async Task EqualSuccessRateUsesSuccessfulRowCountAsTieBreaker()
    {
        WriteKindCsv(
            Enumerable.Repeat("data", 76)
                .Concat(Enumerable.Repeat("bad", 4))
                .Concat(Enumerable.Repeat("data", 19))
                .Concat(Enumerable.Repeat("bad", 1)));
        SaveTemplate(
            "full.cantemplate",
            KindTemplate("full", ["data"], headerRows: 1));
        SaveTemplate(
            "tail.cantemplate",
            KindTemplate("tail", ["data"], headerRows: 81));

        var result = await CreateService().DiscoverAsync(_csvPath);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Matched));
            Assert.That(result.SelectedCandidate?.TemplateName, Is.EqualTo("full"));
            Assert.That(result.SelectedCandidate?.Match?.SuccessRate, Is.EqualTo(0.95d));
            Assert.That(result.SelectedCandidate?.Match?.SuccessfulRows, Is.EqualTo(95));
        });
    }

    [Test]
    public async Task NewDiscoveryCancelsOlderConcurrentRun()
    {
        SaveTemplate("valid.cantemplate", RelativeTemplate("valid"));
        using var service = CreateService();
        using var progress = new BlockingProgress();
        var firstChanceCancellationCount = 0;
        EventHandler<FirstChanceExceptionEventArgs> handler = (_, args) =>
        {
            if (args.Exception is OperationCanceledException &&
                args.Exception.StackTrace?.Contains(
                    "CanDataAnalyse",
                    StringComparison.Ordinal) == true)
            {
                Interlocked.Increment(ref firstChanceCancellationCount);
            }
        };
        AppDomain.CurrentDomain.FirstChanceException += handler;

        CsvTemplateDiscoveryResult newerResult;
        CsvTemplateDiscoveryResult olderResult;
        try
        {
            var older = service.DiscoverAsync(_csvPath, progress);
            Assert.That(progress.Entered.Wait(TimeSpan.FromSeconds(5)), Is.True);

            var newer = service.DiscoverAsync(_csvPath);
            newerResult = await newer;
            progress.Release.Set();
            olderResult = await older;
        }
        finally
        {
            progress.Release.Set();
            AppDomain.CurrentDomain.FirstChanceException -= handler;
        }

        Assert.Multiple(() =>
        {
            Assert.That(newerResult.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Matched));
            Assert.That(olderResult.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Canceled));
            Assert.That(firstChanceCancellationCount, Is.Zero);
        });
    }

    [Test]
    [NonParallelizable]
    public async Task RepositoryTemp2DiscoveryDoesNotThrowForExpectedCandidateMismatches()
    {
        var assets = Path.Combine(FindRepositoryRoot(), "assets");
        using var service = new CsvTemplateDiscoveryService(
            new CsvTemplateLibrary(assets));
        var firstChanceExceptions = new List<Exception>();
        EventHandler<FirstChanceExceptionEventArgs> handler = (_, args) =>
        {
            if (args.Exception.StackTrace?.Contains(
                    "CanDataAnalyse",
                    StringComparison.Ordinal) == true)
            {
                lock (firstChanceExceptions)
                {
                    firstChanceExceptions.Add(args.Exception);
                }
            }
        };
        AppDomain.CurrentDomain.FirstChanceException += handler;

        CsvTemplateDiscoveryResult result;
        try
        {
            result = await service.DiscoverAsync(
                Path.Combine(assets, "temp2.csv"));
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= handler;
        }

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Matched));
            Assert.That(
                result.SelectedCandidate?.TemplateName,
                Is.EqualTo("temp2 GBK 多列 Data"));
            Assert.That(
                firstChanceExceptions,
                Is.Empty,
                string.Join(
                    Environment.NewLine,
                    firstChanceExceptions
                        .GroupBy(exception => exception.GetType().Name)
                        .Select(group => $"{group.Key}: {group.Count()}")));
        });
    }

    [Test]
    public async Task LargeCsvUsesBoundedSamplingReportsProgressAndCancels()
    {
        using (var stream = new FileStream(
                   _csvPath,
                   FileMode.Create,
                   FileAccess.Write,
                   FileShare.Read))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.WriteLine("time,id,dlc,data");
            for (var index = 0; index < 1000; index++)
            {
                writer.WriteLine($"{index},123,1,11");
            }
            writer.Flush();
            stream.SetLength(205L * 1024 * 1024);
        }
        for (var index = 0; index < 3; index++)
        {
            SaveTemplate(
                $"template-{index}.cantemplate",
                RelativeTemplate($"template-{index}"));
        }
        using var service = CreateService();
        var progress = new RecordingProgress();
        var before = GC.GetTotalMemory(forceFullCollection: true);

        var result = await service.DiscoverAsync(_csvPath, progress);

        var retainedGrowth =
            GC.GetTotalMemory(forceFullCollection: true) - before;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var canceled = await service.DiscoverAsync(
            _csvPath,
            cancellationToken: cancellation.Token);

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.ChoiceRequired));
            Assert.That(result.Candidates, Has.Count.EqualTo(3));
            Assert.That(
                result.Candidates.All(candidate =>
                    candidate.Match?.CandidateRows == 1000),
                Is.True);
            Assert.That(progress.Values.Any(value =>
                value.CompletedCandidates == 3 &&
                value.TotalCandidates == 3), Is.True);
            Assert.That(retainedGrowth, Is.LessThan(64L * 1024 * 1024));
            Assert.That(canceled.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Canceled));
        });
    }

    private CsvTemplateDiscoveryService CreateService() =>
        new(new CsvTemplateLibrary(_directory));

    [Test]
    public async Task BundledTemplatesAutomaticallyMatchMillisecondMultiColumnSample()
    {
        var repositoryRoot = FindRepositoryRoot();
        foreach (var templatePath in Directory.EnumerateFiles(
                     Path.Combine(repositoryRoot, "assets"),
                     "*.cantemplate",
                     SearchOption.TopDirectoryOnly))
        {
            File.Copy(
                templatePath,
                Path.Combine(_directory, Path.GetFileName(templatePath)));
        }

        var correctTemplate = new CsvTemplateSerializer().Load(Path.Combine(
            repositoryRoot,
            "assets",
            "time-ms-multicolumn.cantemplate"));
        SaveTemplate(
            "wrong-seconds.cantemplate",
            correctTemplate with
            {
                Name = "错误秒单位",
                TimeUnit = CsvTimeUnit.Seconds
            });

        using var service = CreateService();
        var result = await service.DiscoverAsync(Path.Combine(
            repositoryRoot,
            "assets",
            "csv-samples",
            "temp.csv"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(CsvTemplateDiscoveryStatus.Matched));
            Assert.That(result.SelectedCandidate, Is.Not.Null);
            Assert.That(
                result.SelectedCandidate!.Template!.Name,
                Is.EqualTo("Time(ms) 多列 Data"));
            Assert.That(result.SelectedCandidate.Match!.SuccessRate, Is.EqualTo(1d));
            Assert.That(
                result.Candidates.Single(candidate => candidate.TemplateName == "错误秒单位")
                    .FailureKind,
                Is.EqualTo(CsvTemplateCandidateFailureKind.TimestampUnitMismatch));
        });
    }

    private void SaveTemplate(string fileName, CsvTemplate template) =>
        new CsvTemplateSerializer().Save(
            Path.Combine(_directory, fileName),
            template);

    private static CsvTemplate RelativeTemplate(string name) =>
        CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Name = name,
            Encoding = CsvFileEncoding.Utf8,
            Columns = new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 3,
                Data: 4),
            TimestampFormat = CsvTimestampFormat.RelativeNumber
        };

    private static CsvTemplate UsbCanTemplate() =>
        new(
            "USBCAN-II",
            CsvFileEncoding.Utf8,
            ",",
            1,
            new CsvColumnMappings(
                Timestamp: 1,
                CanId: 14,
                Dlc: 17,
                Data: 21,
                Channel: 5,
                Direction: 8,
                FrameFormat: 15,
                FrameKind: 16),
            CsvTimestampFormat.DateTimeText,
            CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal,
            CsvDataFormat.SingleColumnHexBytes,
            TimestampPattern: "'['yyyy-MM-dd HH:mm:ss.fff']'",
            FrameTextMappings: new CsvFrameTextMappings(
                ["standard", "std"],
                ["extended", "extend", "ext"],
                ["data"],
                ["remote", "rtr"],
                ["error"]));

    private static CsvTemplate UsbCanToolEightColumnTemplate() =>
        CsvTemplate.CreateCurrentSampleTemplate() with
        {
            Name = "USB-CAN Tool 8列导出",
            TimestampFormat = CsvTimestampFormat.RelativeNumber,
            TimeUnit = CsvTimeUnit.Seconds
        };

    private void WriteKindCsv(IEnumerable<string> kinds)
    {
        var rows = kinds.Select((kind, index) =>
            $"{index},123,{kind},1,11");
        File.WriteAllText(
            _csvPath,
            string.Join(
                Environment.NewLine,
                new[] { "time,id,kind,dlc,data" }.Concat(rows)),
            new UTF8Encoding(false));
    }

    private static CsvTemplate KindTemplate(
        string name,
        IReadOnlyList<string> dataAliases,
        int headerRows = 1) =>
        new(
            name,
            CsvFileEncoding.Utf8,
            ",",
            headerRows,
            new CsvColumnMappings(
                Timestamp: 1,
                CanId: 2,
                Dlc: 4,
                Data: 5,
                FrameKind: 3),
            CsvTimestampFormat.RelativeNumber,
            CsvCanIdFormat.Hexadecimal,
            CsvDlcFormat.DecimalOrHexadecimal,
            CsvDataFormat.SingleColumnHexBytes,
            FrameTextMappings: new CsvFrameTextMappings(
                ["standard"],
                ["extended"],
                dataAliases,
                ["remote"],
                ["error"]));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "code", "CANDataAnalyse.sln")) &&
                Directory.Exists(Path.Combine(directory.FullName, "assets")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }

    private sealed class BlockingProgress : IProgress<CsvTemplateDiscoveryProgress>, IDisposable
    {
        private int _hasBlocked;

        public ManualResetEventSlim Entered { get; } = new(false);

        public ManualResetEventSlim Release { get; } = new(false);

        public void Report(CsvTemplateDiscoveryProgress value)
        {
            if (value.CurrentTemplateName is null ||
                Interlocked.Exchange(ref _hasBlocked, 1) != 0)
            {
                return;
            }

            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(10));
        }

        public void Dispose()
        {
            Release.Set();
            Entered.Dispose();
            Release.Dispose();
        }
    }

    private sealed class RecordingProgress : IProgress<CsvTemplateDiscoveryProgress>
    {
        public List<CsvTemplateDiscoveryProgress> Values { get; } = new();

        public void Report(CsvTemplateDiscoveryProgress value)
        {
            lock (Values)
            {
                Values.Add(value);
            }
        }
    }
}
