namespace CanDataAnalyse.Devices.ChuangXinUsbCanFd;

internal interface IChuangXinUsbCanFdNativeApi : IDisposable
{
    IReadOnlyList<ChuangXinUsbCanFdBoardInfo> FindDevices();

    nint OpenDevice(ChuangXinUsbCanFdDeviceProfile profile, int deviceIndex);

    uint CloseDevice(nint deviceHandle);

    uint ReadDeviceInfo(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int deviceIndex,
        out ChuangXinUsbCanFdBoardInfo boardInfo);

    uint SetBaudRate(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        int bitrate);

    uint SetDataBitrate(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        int bitrate);

    uint SetProtocol(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        CanDataAnalyse.Core.Domain.CanProtocolType protocol);

    uint SetTermination(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        bool enabled);

    nint InitializeChannel(
        nint deviceHandle,
        ChuangXinUsbCanFdDeviceProfile profile,
        int channelIndex,
        ChuangXinUsbCanFdInitConfiguration configuration);

    uint ClearBuffer(nint channelHandle);

    uint StartChannel(nint channelHandle);

    uint ResetChannel(nint channelHandle);

    uint IsDeviceOnline(nint deviceHandle);

    uint GetReceiveCount(
        nint channelHandle,
        CanDataAnalyse.Core.Domain.CanProtocolType protocol);

    ChuangXinUsbCanFdReceiveResult Receive(
        nint channelHandle,
        int capacity,
        int waitTimeMilliseconds);

    ChuangXinCanFdReceiveResult ReceiveCanFd(
        nint channelHandle,
        int capacity,
        int waitTimeMilliseconds);

    uint Transmit(nint channelHandle, IReadOnlyList<ChuangXinUsbCanFdObject> frames);

    uint TransmitCanFd(nint channelHandle, IReadOnlyList<ChuangXinCanFdObject> frames);
}

internal sealed record ChuangXinUsbCanFdBoardInfo(
    ChuangXinUsbCanFdDeviceProfile Profile,
    int DeviceIndex,
    string SerialNumber,
    string HardwareType,
    int ChannelCount,
    string HardwareVersion,
    string FirmwareVersion,
    string DriverVersion,
    string InterfaceVersion);

internal readonly record struct ChuangXinUsbCanFdInitConfiguration(
    uint AcceptanceCode,
    uint AcceptanceMask,
    byte Filter,
    byte Mode,
    CanDataAnalyse.Core.Domain.CanProtocolType Protocol);

internal sealed record ChuangXinUsbCanFdObject(
    uint CanId,
    int DataLength,
    IReadOnlyList<byte> Data,
    ulong Timestamp,
    uint TransmitType = 0);

internal sealed record ChuangXinCanFdObject(
    uint CanId,
    int DataLength,
    IReadOnlyList<byte> Data,
    byte Flags,
    ulong Timestamp,
    uint TransmitType = 0);

internal sealed record ChuangXinUsbCanFdReceiveResult(
    uint NativeResult,
    IReadOnlyList<ChuangXinUsbCanFdObject> Frames);

internal sealed record ChuangXinCanFdReceiveResult(
    uint NativeResult,
    IReadOnlyList<ChuangXinCanFdObject> Frames);
