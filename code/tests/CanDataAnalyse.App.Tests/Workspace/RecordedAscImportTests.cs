using System.IO;
using CanDataAnalyse.App.Workspace;
using CanDataAnalyse.Core.CsvTemplates;
using CanDataAnalyse.Core.Dbc;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Tests.Workspace;

public sealed class RecordedAscImportTests
{
    [Test]
    public async Task SelectingSecondVolumeImportsWholeSetAndGeneratesBothVolumes()
    {
        using var fixture = new RecordingFixture();
        var controller = new MainWorkspaceController();
        var result = await CreateCoordinator(controller).ImportAsync([fixture.SecondPath]);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True, result.ErrorMessage);
            Assert.That(controller.LogPath, Is.EqualTo(fixture.FirstPath));
            Assert.That(controller.RecordingSetSummary?.VolumeCount, Is.EqualTo(2));
            Assert.That(controller.RecordingSetSummary?.FrameCount, Is.EqualTo(3));
            Assert.That(controller.RecordingSetSummary?.FramesWithoutDeviceTime, Is.EqualTo(1));
        });

        var chart = await new WorkspaceChartLoader().LoadAsync(
            Database(), new LogParseRequest(controller.LogPath!),
            [new SelectedSignal(0x100, CanFrameFormat.Standard, "Message", "Value",
                string.Empty, "#2563EB", true)], null, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(chart.ParseSummary.DataFrames, Is.EqualTo(2));
            Assert.That(chart.Sources.Single().Series.Values, Is.EqualTo(new[] { 1d, 2d }));
            Assert.That(chart.Sources.Single().Series.Timestamps,
                Is.Ordered.Ascending);
        });
    }

    [Test]
    public async Task MissingOrAlteredSidecarRejectsImportWithoutReplacingWorkspace()
    {
        using var fixture = new RecordingFixture();
        var controller = new MainWorkspaceController();
        var oldPath = Path.Combine(fixture.DirectoryPath, "old.asc");
        File.WriteAllText(oldPath, "base hex timestamps absolute");
        controller.SetLog(oldPath, null, null);
        var coordinator = CreateCoordinator(controller);

        var sidecar = OnlineAscStandardCodec.MetadataPath(fixture.SecondPath);
        File.Delete(sidecar);
        var missing = await coordinator.ImportAsync([fixture.SecondPath]);
        Assert.Multiple(() =>
        {
            Assert.That(missing.IsSuccess, Is.False);
            Assert.That(controller.LogPath, Is.EqualTo(oldPath));
        });

        fixture.RewriteSecondVolume();
        File.WriteAllText(sidecar,
            File.ReadAllText(sidecar).Replace("\"DataHex\":\"02\"",
                "\"DataHex\":\"03\"", StringComparison.Ordinal));
        var altered = await coordinator.ImportAsync([fixture.SecondPath]);
        Assert.Multiple(() =>
        {
            Assert.That(altered.IsSuccess, Is.False);
            Assert.That(controller.LogPath, Is.EqualTo(oldPath));
        });
    }

    [Test]
    public async Task DifferentDeviceEpochsAreNotJoinedIntoOneCurve()
    {
        using var fixture = new RecordingFixture(secondEpoch: 1);
        var parser = new WorkspaceChartLoader();
        var exception = Assert.ThrowsAsync<InvalidDataException>(async () =>
            await parser.LoadAsync(Database(), new LogParseRequest(fixture.FirstPath),
                [new SelectedSignal(0x100, CanFrameFormat.Standard, "Message", "Value",
                    string.Empty, "#2563EB", true)], null, CancellationToken.None));
        Assert.That(exception!.Message, Does.Contain("时间域").Or.Contain("time domain"));
    }

    [Test]
    public async Task MissingEarlierVolumeCannotBeImportedFromLaterVolume()
    {
        using var fixture = new RecordingFixture();
        File.Delete(fixture.FirstPath);
        File.Delete(OnlineAscStandardCodec.MetadataPath(fixture.FirstPath));
        var controller = new MainWorkspaceController();

        var result = await CreateCoordinator(controller).ImportAsync([fixture.SecondPath]);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(controller.LogPath, Is.Null);
        });
    }

    private static WorkspaceImportCoordinator CreateCoordinator(MainWorkspaceController controller) =>
        new(controller, new DbcParserLibAdapter(), new UnusedTemplateSelector(),
            new AcceptReplacement());

    private static CanDatabase Database() => new(
        [new CanMessageDefinition(0x100, CanFrameFormat.Standard, "Message", 1,
            "ECU", [new CanSignalDefinition("Value", 0, 8, SignalByteOrder.Intel,
                false, 1, 0, 0, 255, string.Empty, [], [])])]);

    private sealed class UnusedTemplateSelector : IWorkspaceTemplateSelector
    {
        public bool TrySelectTemplate(out CsvTemplate? template, out string? templatePath)
        {
            template = null;
            templatePath = null;
            return false;
        }
    }

    private sealed class AcceptReplacement : IWorkspaceReplacementPrompt
    {
        public bool ConfirmReplacement(IReadOnlyList<string> replacementItems) => true;
    }

    private sealed class RecordingFixture : IDisposable
    {
        private readonly OnlineAscV1Header _header;
        private readonly long _secondEpoch;

        public RecordingFixture(long secondEpoch = 0)
        {
            _secondEpoch = secondEpoch;
            DirectoryPath = Path.Combine(Path.GetTempPath(),
                "recorded-asc-import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            FirstPath = Path.Combine(DirectoryPath, "capture.part0001.asc");
            SecondPath = Path.Combine(DirectoryPath, "capture.part0002.asc");
            _header = new OnlineAscV1Header(Guid.NewGuid(), Guid.NewGuid(),
                "virtual", "device", 1,
                OnlineAscV1TimestampCapability.From(CanDeviceTimestampCapability.CreateCounter(
                    true, false, 1, 10, 32, CanDeviceTimestampScope.Device,
                    CanDeviceTimestampResetBehavior.DeviceOpen)));
            WriteVolume(FirstPath, 1, [Frame(1, 1, 0)], continues: true);
            RewriteSecondVolume();
        }

        public string DirectoryPath { get; }
        public string FirstPath { get; }
        public string SecondPath { get; }

        public void RewriteSecondVolume() => WriteVolume(SecondPath, 2,
            [Frame(2, 2, _secondEpoch), Frame(3, 3, _secondEpoch, timed: false)],
            continues: false);

        private OnlineCanFrame Frame(long sequence, byte value, long epoch, bool timed = true)
        {
            var seconds = timed ? sequence / 10d : (double?)null;
            return new OnlineCanFrame(_header.SessionId, _header.AdapterType,
                _header.DeviceInstanceId, 0,
                timed ? CanFrameDirection.Receive : CanFrameDirection.Transmit,
                DateTimeOffset.Parse("2026-09-29T15:22:16+08:00").AddSeconds(sequence),
                sequence, timed ? (ulong)sequence : null,
                timed ? "device" : null, epoch, seconds,
                timed ? 0.1 : null, sequence, 0, sequence,
                CanFrame.CreateClassicDataFrame(seconds ?? double.NaN, 0x100,
                    CanFrameFormat.Standard, [value], 0,
                    timed ? CanFrameDirection.Receive : CanFrameDirection.Transmit),
                timed ? 0 : null);
        }

        private void WriteVolume(string path, int index, OnlineCanFrame[] frames, bool continues)
        {
            var header = _header with { PartIndex = index };
            using var asc = new StreamWriter(path);
            using var metadata = new StreamWriter(OnlineAscStandardCodec.MetadataPath(path));
            OnlineAscStandardCodec.WriteHeader(asc,
                DateTimeOffset.Parse("2026-09-29T15:22:16+08:00").AddSeconds(index - 1));
            OnlineAscV1Codec.WriteHeader(metadata, header);
            var timeline = new OnlineAscStandardTimeline(header.TimestampCapability);
            foreach (var frame in frames)
            {
                OnlineAscStandardCodec.WriteFrame(asc, frame, timeline);
                OnlineAscV1Codec.WriteFrameMetadata(metadata, header, frame);
            }
            OnlineAscStandardCodec.WriteEnd(asc);
            OnlineAscV1Codec.WriteEnd(metadata, new OnlineAscV1End(frames.Length,
                frames[^1].SessionSequence, true, Continues: continues));
        }

        public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
    }
}
