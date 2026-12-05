using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Errors;
using CanDataAnalyse.Devices.Frames;

namespace CanDataAnalyse.Devices.Adapters;

public interface ICanDeviceProvider
{
    CanAdapterDescriptor Adapter { get; }

    IReadOnlyList<CanSupportedDeviceType> SupportedDeviceTypes =>
        Array.Empty<CanSupportedDeviceType>();

    ValueTask<IReadOnlyList<CanDeviceDescriptor>> EnumerateAsync(
        CancellationToken cancellationToken);

    ValueTask<ICanDeviceConnection> OpenAsync(
        CanDeviceDescriptor device,
        CancellationToken cancellationToken);
}

public interface ICanDeviceConnection : IAsyncDisposable
{
    CanDeviceDescriptor Device { get; }

    ValueTask<CanOperationResult> ConfigureChannelAsync(
        CanChannelConfiguration configuration,
        CancellationToken cancellationToken);

    ValueTask<CanOperationResult> StartChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken);

    ValueTask<CanOperationResult> StopChannelAsync(
        int channelIndex,
        CancellationToken cancellationToken);

    ValueTask<CanReceiveBatch> ReceiveAsync(
        int channelIndex,
        CancellationToken cancellationToken);

    ValueTask<CanSendConfirmation> SendAsync(
        CanSendRequest request,
        CancellationToken cancellationToken);

    ValueTask<CanDeviceRuntimeStatus> GetStatusAsync(
        CancellationToken cancellationToken);

    ValueTask<CanOperationResult> CloseAsync(CancellationToken cancellationToken);
}

public interface IBufferedCanDeviceConnection
{
    ValueTask<CanReceiveBatch> DrainBufferedReceiveAsync(
        int channelIndex,
        CancellationToken cancellationToken);
}

public sealed record CanDeviceRuntimeStatus(
    bool IsConnected,
    IReadOnlyDictionary<int, bool> RunningChannels,
    CanDeviceError? LastError = null);
