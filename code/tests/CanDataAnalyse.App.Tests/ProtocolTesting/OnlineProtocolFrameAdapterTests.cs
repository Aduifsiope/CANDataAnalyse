using System.IO;
using CanDataAnalyse.App.ProtocolTesting;
using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Core.ProtocolTesting;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.Tests.ProtocolTesting;

public sealed class OnlineProtocolFrameAdapterTests
{
    private readonly Guid sessionId = Guid.NewGuid();
    private readonly Guid recordingId = Guid.NewGuid();
    private static readonly OnlineAscV1TimestampCapability Capability = OnlineAscV1TimestampCapability.From(
        CanDeviceTimestampCapability.CreateCounter(true, false, 1, 10000, 32,
            CanDeviceTimestampScope.Channel, CanDeviceTimestampResetBehavior.ChannelStart));

    [Test]
    public void OnlySelectedChannelReceiveFramesEstablishTheExactTimeline()
    {
        var adapter = Adapter();
        Assert.That(adapter.Adapt(Frame(1, 90000, channel: 1) with { DeviceTimeEpoch = 9 }), Is.Null);
        var first = adapter.Adapt(Frame(2, 100));
        Assert.That(first!.TimestampSeconds, Is.EqualTo(0.01m));
        Assert.That(adapter.Adapt(Frame(3, 99999) with { Direction = CanFrameDirection.Transmit }), Is.Null);
        var next = adapter.Adapt(Frame(4, 101) with { HostTimestamp = DateTimeOffset.MinValue, HostMonotonicTicks = -1 });
        Assert.Multiple(() =>
        {
            Assert.That(next!.TimestampSeconds, Is.EqualTo(0.0101m));
            Assert.That(next.Source.RecordNumber, Is.EqualTo(4));
            Assert.That(next.Source.FirstLine, Is.Zero, "Live input must not invent an ASC line number before recording completes.");
            Assert.That(next.Source.Online!.RecordingId, Is.EqualTo(recordingId));
            Assert.That(next.Source.Online.SessionId, Is.EqualTo(sessionId));
            Assert.That(next.Source.Online.SessionSequence, Is.EqualTo(4));
        });
    }

    [TestCase(100ul, 0ul, 0L, 32, 1000ul, "0.1")]
    [TestCase(100ul, 0ul, 0L, 32, 10000ul, "0.01")]
    [TestCase(100ul, 0ul, 0L, 32, 1000000ul, "0.0001")]
    [TestCase(1ul, 254ul, 1L, 8, 10000ul, "0.0003")]
    [TestCase(18446744073709551614ul, 18446744073709551612ul, 0L, 64, 1000000000ul, "0.000000002")]
    public void DeviceResolutionAndCounterWrapAreConvertedWithoutDoubleArithmetic(ulong raw, ulong zero,
        long wraps, int bits, ulong denominator, string expected)
    {
        var capability = OnlineAscV1TimestampCapability.From(CanDeviceTimestampCapability.CreateCounter(true, false,
            1, denominator, bits, CanDeviceTimestampScope.Channel, CanDeviceTimestampResetBehavior.ChannelStart));
        var seconds = decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture);
        var frame = Frame(1, 0) with { DeviceTimestampRaw = raw, DeviceTimeZeroRaw = zero, DeviceTimeWrapCount = wraps,
            DeviceRelativeTimeSeconds = (double)seconds, DeviceTimestampResolutionSeconds = 1d / denominator,
            Frame = CanFrame.CreateDataFrame((double)seconds, 0x100, CanFrameFormat.Standard, [0, 5]) };
        Assert.That(Adapter(capability).Adapt(frame)!.TimestampSeconds, Is.EqualTo(seconds));
    }

    [TestCase("session", "ONLINE_SOURCE_CHANGED")]
    [TestCase("adapter", "ONLINE_SOURCE_CHANGED")]
    [TestCase("device", "ONLINE_SOURCE_CHANGED")]
    [TestCase("domain", "ONLINE_TIMELINE_CHANGED")]
    [TestCase("epoch", "ONLINE_TIMELINE_CHANGED")]
    [TestCase("zero", "ONLINE_TIMELINE_CHANGED")]
    [TestCase("sequence", "ONLINE_SEQUENCE_INVALID")]
    [TestCase("time", "ONLINE_TIME_REGRESSION")]
    [TestCase("missing", "ONLINE_DEVICE_TIME_MISSING")]
    [TestCase("negative-wrap", "ONLINE_TIME_METADATA_INVALID")]
    [TestCase("double", "ONLINE_TIME_METADATA_INCONSISTENT")]
    [TestCase("frame-time", "ONLINE_TIME_METADATA_INCONSISTENT")]
    public void InvalidSelectedSourceLatchesAnErrorWithOriginalEvidence(string kind, string code)
    {
        var adapter = Adapter(); adapter.Adapt(Frame(1, 100));
        var frame = Frame(2, 101);
        frame = kind switch
        {
            "session" => frame with { SessionId = Guid.NewGuid() },
            "adapter" => frame with { AdapterType = "different" },
            "device" => frame with { DeviceInstanceId = "different" },
            "domain" => frame with { DeviceTimeDomainId = "new-domain" },
            "epoch" => frame with { DeviceTimeEpoch = 1 },
            "zero" => frame with { DeviceTimeZeroRaw = 1, DeviceRelativeTimeSeconds = 0.01,
                Frame = CanFrame.CreateDataFrame(0.01, 0x100, CanFrameFormat.Standard, [0, 5]) },
            "sequence" => frame with { SessionSequence = 1 },
            "time" => Frame(2, 99),
            "missing" => frame with { DeviceTimestampRaw = null },
            "negative-wrap" => frame with { DeviceTimeWrapCount = -1 },
            "double" => frame with { DeviceRelativeTimeSeconds = 500 },
            _ => frame with { Frame = CanFrame.CreateDataFrame(500, 0x100, CanFrameFormat.Standard, [0, 5]) }
        };
        var error = Assert.Throws<ProtocolInputException>(() => adapter.Adapt(frame))!;
        Assert.Multiple(() =>
        {
            Assert.That(error.Code, Is.EqualTo(code));
            Assert.That(error.EvidenceSource!.FirstLine, Is.Zero);
            Assert.That(error.EvidenceSource.Online!.RecordingId, Is.EqualTo(recordingId));
            Assert.That(error.EvidenceSource.Online.SessionSequence, Is.EqualTo(frame.SessionSequence));
        });
        Assert.Throws<InvalidOperationException>(() => adapter.Adapt(Frame(3, 102)));
    }

    [Test]
    public void NonTerminatingDeviceTimeIsRejectedRatherThanRounded()
    {
        var capability = OnlineAscV1TimestampCapability.From(CanDeviceTimestampCapability.CreateCounter(true, false,
            1, 3, 32, CanDeviceTimestampScope.Channel, CanDeviceTimestampResetBehavior.ChannelStart));
        var frame = Frame(1, 1) with { DeviceRelativeTimeSeconds = 1d / 3, DeviceTimestampResolutionSeconds = 1d / 3,
            Frame = CanFrame.CreateDataFrame(1d / 3, 0x100, CanFrameFormat.Standard, [0, 5]) };
        Assert.That(Assert.Throws<ProtocolInputException>(() => Adapter(capability).Adapt(frame))!.Code,
            Is.EqualTo("ONLINE_TIME_PRECISION_UNSUPPORTED"));
    }

    [Test]
    public void EqualDeviceTimesRetainDistinctSessionSequenceOrder()
    {
        var adapter = Adapter();
        var first = adapter.Adapt(Frame(1, 100)); var second = adapter.Adapt(Frame(2, 100));
        Assert.That(first!.TimestampSeconds, Is.EqualTo(second!.TimestampSeconds));
        Assert.That(first.Source.RecordNumber, Is.LessThan(second.Source.RecordNumber));
    }

    private OnlineProtocolFrameAdapter Adapter(OnlineAscV1TimestampCapability? capability = null) => new(new(sessionId, recordingId, 0,
        Path.Combine(TestContext.CurrentContext.TestDirectory, "recording.part0001.asc"), "virtual", "m25-input"), capability ?? Capability);

    private OnlineCanFrame Frame(long sequence, ulong raw, int channel = 0)
    {
        var seconds = raw / 10000d;
        return new(sessionId, "virtual", "m25-input", channel, CanFrameDirection.Receive,
            DateTimeOffset.Now, sequence, raw, "channel-" + channel, 0, seconds, 0.0001,
            sequence, 0, sequence, CanFrame.CreateClassicDataFrame(seconds, 0x100,
                CanFrameFormat.Standard, [0, 5], channel + 1, CanFrameDirection.Receive), 0);
    }
}
