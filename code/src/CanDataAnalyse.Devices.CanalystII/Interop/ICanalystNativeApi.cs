namespace CanDataAnalyse.Devices.CanalystII;

internal interface ICanalystNativeApi : IDisposable
{
    IReadOnlyList<CanalystBoardInfo> FindDevices();

    uint OpenDevice(int deviceIndex);

    uint CloseDevice(int deviceIndex);

    uint ReadBoardInfo(int deviceIndex, out CanalystBoardInfo boardInfo);

    uint InitializeChannel(
        int deviceIndex,
        int channelIndex,
        CanalystInitConfiguration configuration);

    uint ClearBuffer(int deviceIndex, int channelIndex);

    uint StartChannel(int deviceIndex, int channelIndex);

    uint ResetChannel(int deviceIndex, int channelIndex);

    uint GetReceiveCount(int deviceIndex, int channelIndex);

    CanalystReceiveResult Receive(
        int deviceIndex,
        int channelIndex,
        int capacity,
        int waitTimeMilliseconds);

    uint Transmit(
        int deviceIndex,
        int channelIndex,
        IReadOnlyList<CanalystCanObject> frames);
}

internal sealed record CanalystBoardInfo(
    int DeviceIndex,
    string SerialNumber,
    string HardwareType,
    int ChannelCount,
    ushort HardwareVersion,
    ushort FirmwareVersion,
    ushort DriverVersion,
    ushort InterfaceVersion);

internal readonly record struct CanalystInitConfiguration(
    uint AcceptanceCode,
    uint AcceptanceMask,
    byte Filter,
    byte Timing0,
    byte Timing1,
    byte Mode);

internal sealed record CanalystCanObject(
    uint Id,
    uint Timestamp,
    bool HasTimestamp,
    byte SendType,
    bool IsRemote,
    bool IsExtended,
    int DataLength,
    IReadOnlyList<byte> Data);

internal sealed record CanalystReceiveResult(
    uint NativeResult,
    IReadOnlyList<CanalystCanObject> Frames);
