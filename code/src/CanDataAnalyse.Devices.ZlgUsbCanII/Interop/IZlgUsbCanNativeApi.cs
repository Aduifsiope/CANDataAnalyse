namespace CanDataAnalyse.Devices.ZlgUsbCanII;

internal interface IZlgUsbCanNativeApi : IDisposable
{
    IReadOnlyList<ZlgUsbCanBoardInfo> FindDevices();

    nint OpenDevice(ZlgUsbCanDeviceProfile profile, int deviceIndex);

    uint CloseDevice(nint deviceHandle);

    uint ReadDeviceInfo(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int deviceIndex,
        out ZlgUsbCanBoardInfo boardInfo);

    uint SetBaudRate(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        int bitrate);

    uint SetDataBitrate(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        int bitrate);

    uint SetProtocol(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        CanDataAnalyse.Core.Domain.CanProtocolType protocol);

    uint SetTermination(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        bool enabled);

    nint InitializeChannel(
        nint deviceHandle,
        ZlgUsbCanDeviceProfile profile,
        int channelIndex,
        ZlgUsbCanInitConfiguration configuration);

    uint ClearBuffer(nint channelHandle);

    uint StartChannel(nint channelHandle);

    uint ResetChannel(nint channelHandle);

    uint IsDeviceOnline(nint deviceHandle);

    uint GetReceiveCount(
        nint channelHandle,
        CanDataAnalyse.Core.Domain.CanProtocolType protocol);

    ZlgUsbCanReceiveResult Receive(
        nint channelHandle,
        int capacity,
        int waitTimeMilliseconds);

    ZlgUsbCanFdReceiveResult ReceiveCanFd(
        nint channelHandle,
        int capacity,
        int waitTimeMilliseconds);

    uint Transmit(nint channelHandle, IReadOnlyList<ZlgUsbCanObject> frames);

    uint TransmitCanFd(nint channelHandle, IReadOnlyList<ZlgUsbCanFdObject> frames);
}

internal sealed record ZlgUsbCanBoardInfo(
    ZlgUsbCanDeviceProfile Profile,
    int DeviceIndex,
    string SerialNumber,
    string HardwareType,
    int ChannelCount,
    string HardwareVersion,
    string FirmwareVersion,
    string DriverVersion,
    string InterfaceVersion);

internal readonly record struct ZlgUsbCanInitConfiguration(
    uint AcceptanceCode,
    uint AcceptanceMask,
    byte Filter,
    byte Mode);

internal sealed record ZlgUsbCanObject(
    uint CanId,
    int DataLength,
    IReadOnlyList<byte> Data,
    ulong Timestamp,
    uint TransmitType = 0);

internal sealed record ZlgUsbCanFdObject(
    uint CanId,
    int DataLength,
    IReadOnlyList<byte> Data,
    byte Flags,
    ulong Timestamp,
    uint TransmitType = 0);

internal sealed record ZlgUsbCanReceiveResult(
    uint NativeResult,
    IReadOnlyList<ZlgUsbCanObject> Frames);

internal sealed record ZlgUsbCanFdReceiveResult(
    uint NativeResult,
    IReadOnlyList<ZlgUsbCanFdObject> Frames);
