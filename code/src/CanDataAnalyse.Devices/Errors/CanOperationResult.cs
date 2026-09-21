namespace CanDataAnalyse.Devices.Errors;

public enum CanDeviceErrorCode
{
    DriverUnavailable,
    DeviceNotFound,
    DeviceBusy,
    DeviceNotOpen,
    ChannelOutOfRange,
    ConfigurationNotSupported,
    ChannelStateInvalid,
    ReceiveFailed,
    SendFailed,
    DeviceDisconnected,
    DriverOverflow,
    ApplicationQueueOverflow,
    Canceled,
    InternalError,
    CloseFailed,
}

public sealed record CanDeviceError(
    CanDeviceErrorCode Code,
    string AdapterErrorCode,
    string DiagnosticMessage,
    bool IsRecoverable);

public sealed record CanOperationResult(bool Succeeded, CanDeviceError? Error)
{
    public static CanOperationResult Success() => new(true, null);

    public static CanOperationResult Failure(
        CanDeviceErrorCode code,
        string diagnosticMessage = "",
        string adapterErrorCode = "",
        bool isRecoverable = false) =>
        new(false, new CanDeviceError(code, adapterErrorCode, diagnosticMessage, isRecoverable));
}

public sealed class CanDeviceOperationException : Exception
{
    public CanDeviceOperationException(CanDeviceError error)
        : base(error.DiagnosticMessage)
    {
        Error = error;
    }

    public CanDeviceError Error { get; }
}
