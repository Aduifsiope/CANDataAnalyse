using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Recording;

namespace CanDataAnalyse.App.Online;

// A reused manual recording is evidence, not a recording owned by the test.
internal sealed record OnlineRecordingLease(Guid RecordingId, Guid TestRunId, bool OwnsRecording);

internal sealed record OnlineRecordingAcquireResult(CanOperationResult Result, OnlineRecordingLease? Lease)
{
    public bool Succeeded => Result.Succeeded;
}

internal sealed record OnlineRecordingStopResult(CanOperationResult Result, OnlineAscRecordingSnapshot? Snapshot)
{
    public bool Succeeded => Result.Succeeded;
    public CanDeviceError? Error => Result.Error;
}
