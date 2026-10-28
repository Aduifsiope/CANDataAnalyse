using System.Diagnostics;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.Devices.Recording;

public sealed record OnlineAscV1RecordingSetSummary(
    Guid RecordingId,
    Guid SessionId,
    int VolumeCount,
    long FrameCount,
    long? FirstSessionSequence,
    long? LastSessionSequence,
    int TimedSegmentCount,
    long FramesWithoutDeviceTime);

public sealed record OnlineAscRecordingVerificationProgress(int VerifiedVolumes, int TotalVolumes, long VerifiedFrames);

public static class OnlineAscV1RecordingSetReader
{
    public static OnlineAscV1RecordingSetSummary Verify(
        IReadOnlyList<string> orderedVolumePaths,
        CancellationToken cancellationToken = default,
        IProgress<OnlineAscRecordingVerificationProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(orderedVolumePaths);
        if (orderedVolumePaths.Count == 0)
            throw new InvalidDataException("An ASC recording set requires at least one volume.");

        OnlineAscV1Header? firstHeader = null;
        long? firstSequence = null;
        long? lastSequence = null;
        long frameCount = 0;
        long framesWithoutDeviceTime = 0;
        var progressClock = Stopwatch.StartNew();
        long lastReport = -100;
        void Report(int verifiedVolumes, bool force = false)
        {
            if (progress is null || !force && progressClock.ElapsedMilliseconds - lastReport < 100) return;
            lastReport = progressClock.ElapsedMilliseconds;
            try { progress.Report(new(verifiedVolumes, orderedVolumePaths.Count, frameCount)); }
            catch (Exception) { /* Verification is independent of optional progress observers. */ }
        }
        Report(0, true);
        var timedSegments = new HashSet<(string Domain, long Epoch)>();
        for (var index = 0; index < orderedVolumePaths.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            void CheckHeader(OnlineAscV1Header header)
            {
                if (header.PartIndex != index + 1)
                    throw new InvalidDataException("ASC recording volumes are missing or out of order.");

                if (firstHeader is null)
                    firstHeader = header;
                else if (header.RecordingId != firstHeader.RecordingId ||
                         header.SessionId != firstHeader.SessionId ||
                         header.AdapterType != firstHeader.AdapterType ||
                         header.DeviceInstanceId != firstHeader.DeviceInstanceId ||
                         header.TimestampCapability != firstHeader.TimestampCapability ||
                         header.OwnerKind != firstHeader.OwnerKind ||
                         header.OwnerTestRunId != firstHeader.OwnerTestRunId)
                    throw new InvalidDataException("ASC recording volumes do not share the same session and device identity.");
            }
            OnlineAscV1End? end = null;
            var volumeFrames = 0L;
            foreach (OnlineCanFrame frame in ReadVolume(orderedVolumePaths[index],
                         CheckHeader, observed => end = observed))
            {
                if ((frameCount & 0xFFF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                if (volumeFrames == 0 && lastSequence is { } previous &&
                    (previous == long.MaxValue || frame.SessionSequence != previous + 1))
                    throw new InvalidDataException("ASC recording has a missing session sequence between volumes.");
                firstSequence ??= frame.SessionSequence;
                lastSequence = frame.SessionSequence;
                volumeFrames++;
                frameCount++;
                Report(index);
                if (frame.DeviceRelativeTimeSeconds is null)
                    framesWithoutDeviceTime++;
                else
                    timedSegments.Add((frame.DeviceTimeDomainId ?? $"channel:{frame.ChannelIndex}",
                        frame.DeviceTimeEpoch));
            }

            if (end is null || end.Continues != (index < orderedVolumePaths.Count - 1) ||
                end.Continues && volumeFrames == 0)
                throw new InvalidDataException("ASC recording set is missing a required volume or final end marker.");
            Report(index + 1, true);
        }
        cancellationToken.ThrowIfCancellationRequested();

        return new OnlineAscV1RecordingSetSummary(firstHeader!.RecordingId,
            firstHeader.SessionId, orderedVolumePaths.Count, frameCount,
            firstSequence, lastSequence, timedSegments.Count, framesWithoutDeviceTime);
    }

    private static IEnumerable<OnlineCanFrame> ReadVolume(
        string path,
        Action<OnlineAscV1Header> headerObserved,
        Action<OnlineAscV1End> endObserved)
    {
        if (File.Exists(OnlineAscStandardCodec.MetadataPath(path)))
        {
            foreach (var frame in OnlineAscStandardCodec.ReadVolume(path,
                         headerObserved, endObserved))
                yield return frame;
            yield break;
        }

        using var reader = new StreamReader(path);
        var firstLine = reader.Peek();
        if (firstLine != '/')
            throw new InvalidDataException("ASC recording metadata sidecar is missing.");
        var header = OnlineAscV1Codec.ReadHeader(reader);
        headerObserved(header);
        foreach (var frame in OnlineAscV1Codec.ReadFrames(reader, header, endObserved))
            yield return frame;
    }
}
