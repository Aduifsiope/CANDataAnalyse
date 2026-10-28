using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Recording;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Tests.Recording;

public sealed class OnlineAscV1RecordingSetReaderTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void VerificationProgressKeepsSyntheticCountsAndCannotAlterTheResult(bool throws)
    {
        var header = Header(1);
        var first = WriteVolume(header, [Frame(header, 10), Frame(header, 11)], true);
        var second = WriteVolume(header with { PartIndex = 2 }, [Frame(header, 12)], false);
        var observed = new List<OnlineAscRecordingVerificationProgress>();
        try
        {
            var result = OnlineAscV1RecordingSetReader.Verify([first, second], progress: new Observer(value =>
            {
                observed.Add(value);
                if (throws) throw new InvalidOperationException("Synthetic observer fault");
            }));
            Assert.That(result.FrameCount, Is.EqualTo(3));
            Assert.That(observed.Last(), Is.EqualTo(new OnlineAscRecordingVerificationProgress(2, 2, 3)));
            Assert.That(observed.Select(p => p.VerifiedFrames), Is.Ordered);
        }
        finally { Delete(first, second); }
    }

    [Test]
    public void CancelFromVerificationProgressCannotReturnACompleteRecording()
    {
        var header = Header(1);
        var path = WriteVolume(header, [Frame(header, 10)], false);
        using var cancellation = new CancellationTokenSource();
        try
        {
            Assert.Throws<OperationCanceledException>(() => OnlineAscV1RecordingSetReader.Verify([path], cancellation.Token,
                new Observer(value => { if (value.VerifiedVolumes == 1) cancellation.Cancel(); })));
        }
        finally { Delete(path); }
    }

    private sealed class Observer(Action<OnlineAscRecordingVerificationProgress> report)
        : IProgress<OnlineAscRecordingVerificationProgress>
    { public void Report(OnlineAscRecordingVerificationProgress value) => report(value); }

    [Test]
    public void VerifiesContiguousPartsWithoutLoadingEveryFrameIntoMemory()
    {
        var header = Header(1);
        var first = WriteVolume(header, [Frame(header, 10), Frame(header, 11)], continues: true);
        var second = WriteVolume(header with { PartIndex = 2 }, [Frame(header, 12)], continues: false);
        try
        {
            var result = OnlineAscV1RecordingSetReader.Verify([first, second]);
            Assert.Multiple(() =>
            {
                Assert.That(result.RecordingId, Is.EqualTo(header.RecordingId));
                Assert.That(result.SessionId, Is.EqualTo(header.SessionId));
                Assert.That(result.VolumeCount, Is.EqualTo(2));
                Assert.That(result.FrameCount, Is.EqualTo(3));
                Assert.That(result.FirstSessionSequence, Is.EqualTo(10));
                Assert.That(result.LastSessionSequence, Is.EqualTo(12));
            });
        }
        finally { Delete(first, second); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RecordingOwnershipMustMatchAcrossAllVolumes(bool changeOwnerKind)
    {
        var header = Header(1) with { OwnerKind = OnlineRecordingOwnerKind.ProtocolTest, OwnerTestRunId = Guid.NewGuid() };
        var first = WriteVolume(header, [Frame(header, 10)], continues: true);
        var other = changeOwnerKind
            ? header with { PartIndex = 2, OwnerKind = OnlineRecordingOwnerKind.Manual, OwnerTestRunId = null }
            : header with { PartIndex = 2, OwnerTestRunId = Guid.NewGuid() };
        var second = WriteVolume(other, [Frame(other, 11)], continues: false);
        try { Assert.Throws<InvalidDataException>(() => OnlineAscV1RecordingSetReader.Verify([first, second])); }
        finally { Delete(first, second); }
    }

    [Test]
    public void MissingLastVolumeIsNeverTreatedAsComplete()
    {
        var header = Header(1);
        var first = WriteVolume(header, [Frame(header, 10)], continues: true);
        try
        {
            Assert.Throws<InvalidDataException>(() => OnlineAscV1RecordingSetReader.Verify([first]));
        }
        finally { Delete(first); }
    }

    [Test]
    public void MissingMiddleSequenceOrVolumeIsRejected()
    {
        var header = Header(1);
        var first = WriteVolume(header, [Frame(header, 10)], continues: true);
        var gap = WriteVolume(header with { PartIndex = 2 }, [Frame(header, 12)], continues: false);
        var missingPart = WriteVolume(header with { PartIndex = 3 }, [Frame(header, 11)], continues: false);
        try
        {
            Assert.Throws<InvalidDataException>(() => OnlineAscV1RecordingSetReader.Verify([first, gap]));
            Assert.Throws<InvalidDataException>(() => OnlineAscV1RecordingSetReader.Verify([first, missingPart]));
        }
        finally { Delete(first, gap, missingPart); }
    }

    [Test]
    public void VolumesFromDifferentSessionsCannotBeCombined()
    {
        var header = Header(1);
        var other = header with { PartIndex = 2, SessionId = Guid.NewGuid() };
        var first = WriteVolume(header, [Frame(header, 10)], continues: true);
        var second = WriteVolume(other, [Frame(other, 11)], continues: false);
        try
        {
            Assert.Throws<InvalidDataException>(() => OnlineAscV1RecordingSetReader.Verify([first, second]));
        }
        finally { Delete(first, second); }
    }

    private static OnlineAscV1Header Header(int part) => new(
        Guid.NewGuid(), Guid.NewGuid(), "virtual", "device-1", part,
        OnlineAscV1TimestampCapability.From(CanDeviceTimestampCapability.None));

    private static OnlineCanFrame Frame(OnlineAscV1Header header, long sequence) => new(
        header.SessionId, header.AdapterType, header.DeviceInstanceId,
        0, CanFrameDirection.Receive, DateTimeOffset.UnixEpoch,
        sequence, null, null, 0, null, null, 1, 0, sequence,
        CanFrame.CreateClassicDataFrame(double.NaN, 0x123,
            CanFrameFormat.Standard, [0xAA], 0, CanFrameDirection.Receive));

    private static string WriteVolume(
        OnlineAscV1Header header, IReadOnlyList<OnlineCanFrame> frames, bool continues)
    {
        var path = Path.Combine(Path.GetTempPath(),
            $"set-{Guid.NewGuid():N}.part{header.PartIndex:D4}.asc");
        using (var writer = new StreamWriter(path))
        {
            OnlineAscV1Codec.WriteHeader(writer, header);
            foreach (var frame in frames) OnlineAscV1Codec.WriteFrame(writer, header, frame);
            OnlineAscV1Codec.WriteEnd(writer, new OnlineAscV1End(
                frames.Count, frames.Count == 0 ? 0 : frames[^1].SessionSequence,
                Complete: true, Continues: continues));
        }
        return path;
    }

    private static void Delete(params string[] paths)
    {
        foreach (var path in paths) if (File.Exists(path)) File.Delete(path);
    }
}
