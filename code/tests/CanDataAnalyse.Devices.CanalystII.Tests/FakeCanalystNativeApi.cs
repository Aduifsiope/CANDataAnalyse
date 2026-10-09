using CanDataAnalyse.Devices.CanalystII;

namespace CanDataAnalyse.Devices.CanalystII.Tests;

internal sealed class FakeCanalystNativeApi : ICanalystNativeApi
{
    public uint CloseResult { get; set; } = 1;

    public uint? TransmitResult { get; set; }

    public Exception? TransmitException { get; set; }

    public uint ResetResult { get; set; } = 1;

    public List<CanalystBoardInfo> Devices { get; } = new();

    public List<int> OpenedDeviceIndexes { get; } = new();

    public List<int> ClosedDeviceIndexes { get; } = new();

    public List<(int DeviceIndex, int ChannelIndex, CanalystInitConfiguration Configuration)>
        Initializations
    { get; } = new();

    public List<int> ClearedChannels { get; } = new();

    public List<int> StartedChannels { get; } = new();

    public List<int> ResetChannels { get; } = new();

    public Queue<uint> ReceiveCounts { get; } = new();

    public Queue<CanalystReceiveResult> ReceiveResults { get; } = new();

    public List<(int DeviceIndex, int ChannelIndex, IReadOnlyList<CanalystCanObject> Frames)>
        Transmissions
    { get; } = new();

    public IReadOnlyList<CanalystBoardInfo> FindDevices() => Devices.ToArray();

    public uint OpenDevice(int deviceIndex)
    {
        OpenedDeviceIndexes.Add(deviceIndex);
        return 1;
    }

    public uint CloseDevice(int deviceIndex)
    {
        ClosedDeviceIndexes.Add(deviceIndex);
        return CloseResult;
    }

    public uint ReadBoardInfo(int deviceIndex, out CanalystBoardInfo boardInfo)
    {
        boardInfo = Devices.Single(device => device.DeviceIndex == deviceIndex);
        return 1;
    }

    public uint InitializeChannel(
        int deviceIndex,
        int channelIndex,
        CanalystInitConfiguration configuration)
    {
        Initializations.Add((deviceIndex, channelIndex, configuration));
        return 1;
    }

    public uint ClearBuffer(int deviceIndex, int channelIndex)
    {
        ClearedChannels.Add(channelIndex);
        return 1;
    }

    public uint StartChannel(int deviceIndex, int channelIndex)
    {
        StartedChannels.Add(channelIndex);
        return 1;
    }

    public uint ResetChannel(int deviceIndex, int channelIndex)
    {
        ResetChannels.Add(channelIndex);
        return ResetResult;
    }

    public uint GetReceiveCount(int deviceIndex, int channelIndex) =>
        ReceiveCounts.Count > 0 ? ReceiveCounts.Dequeue() : 0;

    public CanalystReceiveResult Receive(
        int deviceIndex,
        int channelIndex,
        int capacity,
        int waitTimeMilliseconds) =>
        ReceiveResults.Count > 0
            ? ReceiveResults.Dequeue()
            : new CanalystReceiveResult(0, Array.Empty<CanalystCanObject>());

    public uint Transmit(
        int deviceIndex,
        int channelIndex,
        IReadOnlyList<CanalystCanObject> frames)
    {
        Transmissions.Add((deviceIndex, channelIndex, frames.ToArray()));
        if (TransmitException is not null) throw TransmitException;
        return TransmitResult ?? checked((uint)frames.Count);
    }

    public void Dispose()
    {
    }
}
