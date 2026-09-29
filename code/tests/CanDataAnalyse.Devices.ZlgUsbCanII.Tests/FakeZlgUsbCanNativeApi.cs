using CanDataAnalyse.Devices.ZlgUsbCanII;

namespace CanDataAnalyse.Devices.ZlgUsbCanII.Tests;

internal sealed class FakeZlgUsbCanNativeApi : IZlgUsbCanNativeApi
{
    private readonly Dictionary<int, nint> _deviceHandles = new();
    private readonly Dictionary<nint, int> _deviceIndexes = new();
    private long _nextHandle = 100;

    public uint CloseResult { get; set; } = 1;

    public uint OnlineResult { get; set; } = ZlgUsbCanNativeLibrary.StatusOnline;

    public uint SetBaudRateResult { get; set; } = 1;

    public uint InitializeResult { get; set; } = 1;

    public uint ClearResult { get; set; } = 1;

    public uint StartResult { get; set; } = 1;

    public uint ResetResult { get; set; } = 1;

    public uint TransmitResult { get; set; } = 1;

    public List<ZlgUsbCanBoardInfo> Devices { get; } = new();

    public List<(uint DeviceType, int DeviceIndex)> OpenedDevices { get; } = new();

    public List<nint> ClosedDeviceHandles { get; } = new();

    public List<(nint DeviceHandle, uint DeviceType, int ChannelIndex, int Bitrate)> BaudRates
    { get; } = new();

    public List<(
        nint DeviceHandle,
        uint DeviceType,
        int ChannelIndex,
        ZlgUsbCanInitConfiguration Configuration)>
        Initializations
    { get; } = new();

    public List<nint> ClearedChannelHandles { get; } = new();

    public List<nint> StartedChannelHandles { get; } = new();

    public List<nint> ResetChannelHandles { get; } = new();

    public Queue<uint> ReceiveCounts { get; } = new();

    public Queue<ZlgUsbCanReceiveResult> ReceiveResults { get; } = new();

    public List<(nint ChannelHandle, IReadOnlyList<ZlgUsbCanObject> Frames)> Transmissions
    { get; } = new();

    public IReadOnlyList<ZlgUsbCanBoardInfo> FindDevices() => Devices.ToArray();

    public nint OpenDevice(ZlgUsbCanDeviceProfile profile, int deviceIndex)
    {
        OpenedDevices.Add((profile.DeviceType, deviceIndex));
        var handle = (nint)Interlocked.Increment(ref _nextHandle);
        _deviceHandles[deviceIndex] = handle;
        _deviceIndexes[handle] = deviceIndex;
        return handle;
    }

    public uint CloseDevice(nint deviceHandle)
    {
        ClosedDeviceHandles.Add(deviceHandle);
        return CloseResult;
    }

    public uint ReadDeviceInfo(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int deviceIndex,
        out ZlgUsbCanBoardInfo boardInfo)
    {
        boardInfo = Devices.Single(device =>
            device.Profile.DeviceType == profile.DeviceType &&
            device.DeviceIndex == deviceIndex);
        return 1;
    }

    public uint SetBaudRate(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        int bitrate)
    {
        BaudRates.Add((deviceHandle, profile.DeviceType, channelIndex, bitrate));
        return SetBaudRateResult;
    }

    public nint InitializeChannel(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        ZlgUsbCanInitConfiguration configuration)
    {
        Initializations.Add((
            deviceHandle,
            profile.DeviceType,
            channelIndex,
            configuration));
        return InitializeResult == 1
            ? (nint)(1000 + channelIndex)
            : 0;
    }

    public uint ClearBuffer(nint channelHandle)
    {
        ClearedChannelHandles.Add(channelHandle);
        return ClearResult;
    }

    public uint StartChannel(nint channelHandle)
    {
        StartedChannelHandles.Add(channelHandle);
        return StartResult;
    }

    public uint ResetChannel(nint channelHandle)
    {
        ResetChannelHandles.Add(channelHandle);
        return ResetResult;
    }

    public uint IsDeviceOnline(nint deviceHandle) => OnlineResult;

    public uint GetReceiveCount(nint channelHandle) =>
        ReceiveCounts.Count > 0 ? ReceiveCounts.Dequeue() : 0;

    public ZlgUsbCanReceiveResult Receive(
        nint channelHandle,
        int capacity,
        int waitTimeMilliseconds) =>
        ReceiveResults.Count > 0
            ? ReceiveResults.Dequeue()
            : new ZlgUsbCanReceiveResult(0, Array.Empty<ZlgUsbCanObject>());

    public uint Transmit(nint channelHandle, IReadOnlyList<ZlgUsbCanObject> frames)
    {
        Transmissions.Add((channelHandle, frames.ToArray()));
        return TransmitResult;
    }

    public void Dispose()
    {
    }
}
