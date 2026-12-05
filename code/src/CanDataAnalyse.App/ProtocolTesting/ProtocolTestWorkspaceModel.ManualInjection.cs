using CanDataAnalyse.Core.Domain;
using CanDataAnalyse.Devices.Capabilities;
using CanDataAnalyse.Devices.Injection;
using CanDataAnalyse.Devices.Session;

namespace CanDataAnalyse.App.ProtocolTesting;

internal sealed partial class ProtocolTestWorkspaceModel
{
    public bool IsManualInjectionOperation => Volatile.Read(ref activeOperation) == 6;

    public Task<BmsInjectionExecutionResult> SetInjectionAsync(Guid sessionId, int channelIndex, ushort parameterId, decimal value) =>
        ExecuteManualInjectionAsync(sessionId, channelIndex, parameterId, value);

    public async Task<BmsInjectionExecutionResult> CancelInjectionAsync(Guid sessionId, int channelIndex, ushort parameterId)
        => await ExecuteManualInjectionAsync(sessionId, channelIndex, parameterId, null);

    private async Task<BmsInjectionExecutionResult> ExecuteManualInjectionAsync(
        Guid sessionId, int channelIndex, ushort parameterId, decimal? value)
    {
        var finished = BeginOperation(6);
        try
        {
            if (parameterId != BmsInjectionRequest.ClearAllCommandId) BmsInjectionParameters.Get(parameterId);
            var session = OnlineWorkspace?.ActiveSession;
            var channel = session?.GetSnapshot().Channels.SingleOrDefault(c => c.ChannelIndex == channelIndex);
            if (sessionId == Guid.Empty || session?.SessionId != sessionId ||
                channel is not { State: CanChannelState.Running, Configuration.Mode: CanChannelMode.Normal,
                    Configuration.Protocol: CanProtocolType.ClassicCan })
                throw new InvalidOperationException("INJECTION_SOURCE_UNAVAILABLE");
            var client = OnlineWorkspace!.GetInjectionClient(sessionId, channelIndex)
                ?? throw new InvalidOperationException("INJECTION_SOURCE_UNAVAILABLE");
            cancellation = new();
            if (disposed != 0) cancellation.Cancel();
            // The same client owns the in-flight slot and waits for SDK cleanup on cancellation.
            return await Task.Run(() =>
            {
                if (value is null) return client.CancelAsync(parameterId, cancellation.Token).AsTask();
                var parameter = BmsInjectionParameters.Get(parameterId);
                return parameter.Kind == BmsInjectionValueKind.RawBytes
                    ? client.SetRawAsync(parameterId, [(byte)value.Value, 0, 0, 0], cancellation.Token).AsTask()
                    : client.SetAsync(parameterId, value.Value, cancellation.Token).AsTask();
            });
        }
        finally
        {
            cancellation?.Dispose(); cancellation = null;
            Interlocked.Exchange(ref activeOperation, 0); finished.TrySetResult();
        }
    }
}
