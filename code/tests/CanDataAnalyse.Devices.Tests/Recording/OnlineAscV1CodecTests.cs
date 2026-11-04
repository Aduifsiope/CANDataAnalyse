using System.Globalization;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.LogParsing;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Tests.Recording;

public sealed class OnlineAscV1CodecTests
{
    private static readonly Guid SessionId = Guid.Parse("d934659b-9df4-44c1-8e54-e6705fb5d70e");
    private static readonly Guid RecordingId = Guid.Parse("ccba74c3-48c6-4c6d-9d82-0dd0b1e3f856");

    [Test]
    public void RecordingOwnerRoundTripsAndLegacyHeadersDefaultToManual()
    {
        var header = Header(1) with { OwnerKind = OnlineRecordingOwnerKind.ProtocolTest, OwnerTestRunId = Guid.NewGuid() };
        using var writer = new StringWriter();
        OnlineAscV1Codec.WriteHeader(writer, header);
        using var reader = new StringReader(writer.ToString());
        Assert.That(OnlineAscV1Codec.ReadHeader(reader), Is.EqualTo(header));
        using var manualWriter = new StringWriter();
        OnlineAscV1Codec.WriteHeader(manualWriter, Header(1));
        var lines = manualWriter.ToString().Split('\n');
        const string prefix = "// CANDataAnalyse:1 header ";
        var json = System.Text.Json.Nodes.JsonNode.Parse(lines[0][prefix.Length..])!.AsObject();
        json.Remove("OwnerKind");
        json.Remove("OwnerTestRunId");
        lines[0] = prefix + json.ToJsonString();
        using var legacyReader = new StringReader(string.Join('\n', lines));
        var legacy = OnlineAscV1Codec.ReadHeader(legacyReader);
        Assert.That(legacy.OwnerKind, Is.EqualTo(OnlineRecordingOwnerKind.Manual));
        Assert.That(legacy.OwnerTestRunId, Is.Null);
        Assert.Throws<InvalidDataException>(() => OnlineAscV1Codec.WriteHeader(new StringWriter(), header with { OwnerTestRunId = null }));
        Assert.Throws<InvalidDataException>(() => OnlineAscV1Codec.WriteHeader(new StringWriter(), header with { OwnerTestRunId = Guid.Empty }));
        Assert.Throws<InvalidDataException>(() => OnlineAscV1Codec.WriteHeader(new StringWriter(), header with { OwnerKind = OnlineRecordingOwnerKind.Manual }));
    }

    [Test]
    public void RoundTripRetainsDeviceTimeAndEveryFrameAcrossTwoIndependentVolumes()
    {
        var frames = new[]
        {
            Frame(1, 0, CanFrameDirection.Receive, 254, "device", 0, 0, 254, 0,
                CanFrame.CreateClassicDataFrame(0, 0x123, CanFrameFormat.Standard,
                    [0x01, 0xA5], 0, CanFrameDirection.Receive)),
            Frame(2, 1, CanFrameDirection.Receive, 1, "device", 0, 0.003, 254, 1,
                CanFrame.CreateCanFdDataFrame(0.003, 0x1028D4D2, CanFrameFormat.Extended,
                    15, Enumerable.Range(0, 64).Select(i => (byte)i).ToArray(), 1,
                    CanFrameDirection.Receive, bitRateSwitch: true)),
            Frame(3, 0, CanFrameDirection.Transmit, null, null, 0, null, null, 0,
                CanFrame.CreateClassicDataFrame(double.NaN, 0x321,
                    CanFrameFormat.Standard, [0x7F], 0, CanFrameDirection.Transmit)),
            Frame(4, 0, CanFrameDirection.Receive, 0, "device", 1, 0, 0, 0,
                CanFrame.CreateClassicRemoteFrame(0, 0x456,
                    CanFrameFormat.Standard, 8, 0, CanFrameDirection.Receive)),
        };

        var first = WriteVolume(1, frames[..2]);
        var second = WriteVolume(2, frames[2..]);
        var restored = ReadVolume(first).Concat(ReadVolume(second)).ToArray();
        Assert.That(restored, Has.Length.EqualTo(frames.Length));
        for (var i = 0; i < frames.Length; i++)
        {
            Assert.Multiple(() =>
            {
                Assert.That(restored[i].SessionId, Is.EqualTo(frames[i].SessionId));
                Assert.That(restored[i].SessionSequence, Is.EqualTo(frames[i].SessionSequence));
                Assert.That(restored[i].ChannelIndex, Is.EqualTo(frames[i].ChannelIndex));
                Assert.That(restored[i].Direction, Is.EqualTo(frames[i].Direction));
                Assert.That(restored[i].HostTimestamp, Is.EqualTo(frames[i].HostTimestamp));
                Assert.That(restored[i].HostMonotonicTicks, Is.EqualTo(frames[i].HostMonotonicTicks));
                Assert.That(restored[i].DeviceTimestampRaw, Is.EqualTo(frames[i].DeviceTimestampRaw));
                Assert.That(restored[i].DeviceTimeDomainId, Is.EqualTo(frames[i].DeviceTimeDomainId));
                Assert.That(restored[i].DeviceTimeEpoch, Is.EqualTo(frames[i].DeviceTimeEpoch));
                Assert.That(restored[i].DeviceRelativeTimeSeconds,
                    Is.EqualTo(frames[i].DeviceRelativeTimeSeconds));
                Assert.That(restored[i].DeviceTimestampResolutionSeconds,
                    Is.EqualTo(frames[i].DeviceTimestampResolutionSeconds));
                Assert.That(restored[i].DeviceTimeZeroRaw, Is.EqualTo(frames[i].DeviceTimeZeroRaw));
                Assert.That(restored[i].DeviceTimeWrapCount, Is.EqualTo(frames[i].DeviceTimeWrapCount));
                Assert.That(restored[i].Frame.Id, Is.EqualTo(frames[i].Frame.Id));
                Assert.That(restored[i].Frame.Protocol, Is.EqualTo(frames[i].Frame.Protocol));
                Assert.That(restored[i].Frame.Kind, Is.EqualTo(frames[i].Frame.Kind));
                Assert.That(restored[i].Frame.DlcCode, Is.EqualTo(frames[i].Frame.DlcCode));
                Assert.That(restored[i].Frame.Data, Is.EqualTo(frames[i].Frame.Data));
                Assert.That(restored[i].Frame.BitRateSwitch, Is.EqualTo(frames[i].Frame.BitRateSwitch));
                Assert.That(restored[i].Frame.ErrorStateIndicator,
                    Is.EqualTo(frames[i].Frame.ErrorStateIndicator));
            });
        }
        Assert.That(double.IsNaN(restored[2].Frame.TimestampSeconds), Is.True);
        Assert.That(second, Does.Not.Contain(" 1970-"), "PC absolute time must not become frame time.");
    }

    [Test]
    public void ExistingAscParserReadsTimedFramesAndIgnoresLosslessComments()
    {
        var frames = new[]
        {
            Frame(1, 0, CanFrameDirection.Receive, 10, "device", 0, 0, 10, 0,
                CanFrame.CreateClassicDataFrame(0, 0x123, CanFrameFormat.Standard,
                    [0xAB], 0, CanFrameDirection.Receive)),
            Frame(2, 1, CanFrameDirection.Receive, 20, "device", 0, 0.001, 10, 0,
                CanFrame.CreateCanFdDataFrame(0.001, 0x1028D4D2,
                    CanFrameFormat.Extended, 8, Enumerable.Range(0, 8).Select(i => (byte)i).ToArray(),
                    1, CanFrameDirection.Receive)),
            Frame(3, 0, CanFrameDirection.Transmit, null, null, 0, null, null, 0,
                CanFrame.CreateClassicDataFrame(double.NaN, 0x321, CanFrameFormat.Standard,
                    [1], 0, CanFrameDirection.Transmit)),
        };
        var asc = WriteVolume(1, frames);
        var parser = new AscIncrementalLogLineParser();
        var parsed = asc.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => parser.ParseLine(line.TrimEnd('\r'))).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(parsed.Count(result => result.Kind == IncrementalLogLineParseKind.DataFrame),
                Is.EqualTo(2));
            Assert.That(parsed.Count(result => result.Kind == IncrementalLogLineParseKind.ErrorLine),
                Is.Zero);
            Assert.That(parsed.Single(result => result.Frame?.Protocol == CanProtocolType.CanFd)
                .Frame!.Data, Is.EqualTo(frames[1].Frame.Data));
        });
    }

    [Test]
    public void UnknownVersionAndMismatchedAscLineFailRatherThanDroppingData()
    {
        var frame = Frame(1, 0, CanFrameDirection.Receive, 10, "device", 0, 0, 10, 0,
            CanFrame.CreateClassicDataFrame(0, 0x123, CanFrameFormat.Standard,
                [0xAB], 0, CanFrameDirection.Receive));
        var asc = WriteVolume(1, [frame]);
        using var unknown = new StringReader(asc.Replace("CANDataAnalyse:1", "CANDataAnalyse:2"));
        Assert.Throws<InvalidDataException>(() => OnlineAscV1Codec.ReadHeader(unknown));

        using var damaged = new StringReader(asc.Replace(" d 1 AB", " d 1 AC"));
        var header = OnlineAscV1Codec.ReadHeader(damaged);
        Assert.Throws<InvalidDataException>(() => OnlineAscV1Codec.ReadFrames(damaged, header).ToArray());

        var withoutEnd = asc[..asc.LastIndexOf("// CANDataAnalyse:1 end ", StringComparison.Ordinal)];
        using var truncated = new StringReader(withoutEnd);
        var truncatedHeader = OnlineAscV1Codec.ReadHeader(truncated);
        Assert.Throws<InvalidDataException>(() =>
            OnlineAscV1Codec.ReadFrames(truncated, truncatedHeader).ToArray());
    }

    [Test]
    public void ClosedUtf8FileCanBeReopenedAndReadWithoutPcTimeSubstitution()
    {
        var path = Path.Combine(Path.GetTempPath(), $"online-asc-v1-{Guid.NewGuid():N}.asc");
        var frame = Frame(1, 0, CanFrameDirection.Transmit, null, null, 0, null, null, 0,
            CanFrame.CreateClassicDataFrame(double.NaN, 0x321, CanFrameFormat.Standard,
                [0x00, 0xFF], 0, CanFrameDirection.Transmit));
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write,
                       FileShare.None))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false)))
            {
                OnlineAscV1Codec.WriteHeader(writer, Header(1));
                OnlineAscV1Codec.WriteFrame(writer, Header(1), frame);
                OnlineAscV1Codec.WriteEnd(writer, new OnlineAscV1End(1, 1, Complete: true));
            }

            using var reader = new StreamReader(path);
            var header = OnlineAscV1Codec.ReadHeader(reader);
            var restored = OnlineAscV1Codec.ReadFrames(reader, header).Single();
            Assert.Multiple(() =>
            {
                Assert.That(restored.SessionSequence, Is.EqualTo(1));
                Assert.That(restored.Frame.Data, Is.EqualTo(new byte[] { 0x00, 0xFF }));
                Assert.That(restored.DeviceRelativeTimeSeconds, Is.Null);
                Assert.That(double.IsNaN(restored.Frame.TimestampSeconds), Is.True);
            });
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Test]
    public void MissingMiddleFrameAndIncompleteEndMarkerAreRejected()
    {
        var first = Frame(10, 0, CanFrameDirection.Receive, 10, "device", 0, 0, 10, 0,
            CanFrame.CreateClassicDataFrame(0, 0x123, CanFrameFormat.Standard,
                [1], 0, CanFrameDirection.Receive));
        var third = Frame(12, 0, CanFrameDirection.Receive, 12, "device", 0, 0.0002, 10, 0,
            CanFrame.CreateClassicDataFrame(0.0002, 0x123, CanFrameFormat.Standard,
                [3], 0, CanFrameDirection.Receive));
        var gap = WriteVolume(1, [first, third]);
        using var reader = new StringReader(gap);
        var header = OnlineAscV1Codec.ReadHeader(reader);
        Assert.Throws<InvalidDataException>(() => OnlineAscV1Codec.ReadFrames(reader, header).ToArray());

        using var text = new StringWriter(CultureInfo.InvariantCulture);
        OnlineAscV1Codec.WriteHeader(text, Header(1));
        OnlineAscV1Codec.WriteFrame(text, Header(1), first);
        OnlineAscV1Codec.WriteEnd(text, new OnlineAscV1End(1, 10, false, "disk full"));
        using var incompleteReader = new StringReader(text.ToString());
        var incompleteHeader = OnlineAscV1Codec.ReadHeader(incompleteReader);
        Assert.Throws<InvalidDataException>(() =>
            OnlineAscV1Codec.ReadFrames(incompleteReader, incompleteHeader).ToArray());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StandardCodecOnlyAcceptsUnsealedOrIncompleteEvidenceWhenExplicitlyRequested(bool incomplete)
    {
        var header = Header(1);
        var frame = Frame(10, 0, CanFrameDirection.Receive, 100, "device", 0, 0, 100, 0,
            CanFrame.CreateClassicDataFrame(0, 0x123, CanFrameFormat.Standard, [1], 0, CanFrameDirection.Receive));
        using var asc = new StringWriter(); using var metadata = new StringWriter();
        OnlineAscStandardCodec.WriteHeader(asc, DateTimeOffset.UnixEpoch); OnlineAscV1Codec.WriteHeader(metadata, header);
        OnlineAscStandardCodec.WriteFrame(asc, frame, new(header.TimestampCapability));
        OnlineAscV1Codec.WriteFrameMetadata(metadata, header, frame);
        if (incomplete) { OnlineAscStandardCodec.WriteEnd(asc); OnlineAscV1Codec.WriteEnd(metadata, new(1, 10, false, "write failed")); }
        Assert.Throws<InvalidDataException>(() => OnlineAscStandardCodec.ReadRecords(new StringReader(asc.ToString()), new StringReader(metadata.ToString())).ToArray());
        var records = OnlineAscStandardCodec.ReadRecords(new StringReader(asc.ToString()), new StringReader(metadata.ToString()),
            allowUnsealed: !incomplete, allowIncompleteEnd: incomplete).ToArray();
        Assert.That(records.Single().Frame.SessionSequence, Is.EqualTo(frame.SessionSequence));
        Assert.That(records.Single().Frame.DeviceTimestampRaw, Is.EqualTo(frame.DeviceTimestampRaw));
        Assert.That(records.Single().Frame.Frame.Data, Is.EqualTo(frame.Frame.Data));
        Assert.That(records.Single().AscLineNumber, Is.EqualTo(5));
        Assert.That(records.Single().MetadataLineNumber, Is.EqualTo(3));
        Assert.Throws<InvalidDataException>(() => OnlineAscStandardCodec.ReadRecords(new StringReader(asc + "garbage\n"), new StringReader(metadata.ToString()),
            allowUnsealed: !incomplete, allowIncompleteEnd: incomplete).ToArray());
    }

    private static string WriteVolume(int part, IReadOnlyList<OnlineCanFrame> frames)
    {
        var header = Header(part);
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        OnlineAscV1Codec.WriteHeader(writer, header);
        foreach (var frame in frames) OnlineAscV1Codec.WriteFrame(writer, header, frame);
        OnlineAscV1Codec.WriteEnd(writer, new OnlineAscV1End(
            frames.Count, frames.Count == 0 ? 0 : frames[^1].SessionSequence,
            Complete: true));
        return writer.ToString();
    }

    private static IEnumerable<OnlineCanFrame> ReadVolume(string asc)
    {
        using var reader = new StringReader(asc);
        var header = OnlineAscV1Codec.ReadHeader(reader);
        Assert.That(header.RecordingId, Is.EqualTo(RecordingId));
        Assert.That(header.TimestampCapability.CounterBitWidth, Is.EqualTo(8));
        return OnlineAscV1Codec.ReadFrames(reader, header).ToArray();
    }

    private static OnlineAscV1Header Header(int part) => new(
        RecordingId, SessionId, "virtual", "device-1", part,
        OnlineAscV1TimestampCapability.From(CanDeviceTimestampCapability.CreateCounter(
            receiveTimestampAvailable: true, sendConfirmationTimestampAvailable: false,
            tickDurationNumerator: 1, tickDurationDenominator: 10_000,
            counterBitWidth: 8, scope: CanDeviceTimestampScope.Device,
            resetBehavior: CanDeviceTimestampResetBehavior.DeviceOpen)));

    private static OnlineCanFrame Frame(long sequence, int channel,
        CanFrameDirection direction, ulong? raw, string? domain,
        long epoch, double? relative, ulong? zero, long wraps, CanFrame can) => new(
            SessionId, "virtual", "device-1", channel, direction,
            DateTimeOffset.UnixEpoch.AddSeconds(sequence), sequence * 100,
            raw, domain, epoch, relative, relative is null ? null : 0.0001,
            sequence, 0, sequence, can, zero, wraps);
}
