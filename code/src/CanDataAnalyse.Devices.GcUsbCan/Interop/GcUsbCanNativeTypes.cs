using System.Runtime.InteropServices;

namespace CanDataAnalyse.Devices.GcUsbCan;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GcUsbCanBoardInfoNative
{
    public ushort HardwareVersion;
    public ushort FirmwareVersion;
    public ushort DriverVersion;
    public ushort InterfaceVersion;
    public ushort IrqNumber;
    public byte ChannelCount;
    public fixed byte SerialNumber[20];
    public fixed byte HardwareType[40];
    public fixed ushort Reserved[4];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GcUsbCanFrameNative
{
    public uint Id;
    public uint Timestamp;
    public byte TimeFlag;
    public byte SendType;
    public byte RemoteFlag;
    public byte ExtendedFlag;
    public byte DataLength;
    public fixed byte Data[8];
    public fixed byte Reserved[3];
}

[StructLayout(LayoutKind.Sequential)]
internal struct GcUsbCanInitNative
{
    public uint AcceptanceCode;
    public uint AcceptanceMask;
    public uint Reserved;
    public byte Filter;
    public byte Timing0;
    public byte Timing1;
    public byte Mode;
}

internal sealed record GcUsbCanBoardInfo(
    uint DeviceType,
    int DeviceIndex,
    string SerialNumber,
    string HardwareType,
    byte ChannelCount,
    ushort HardwareVersion,
    ushort FirmwareVersion,
    ushort DriverVersion,
    ushort InterfaceVersion);

internal sealed record GcUsbCanFrame(
    uint Id,
    uint Timestamp,
    bool HasTimestamp,
    bool IsRemote,
    bool IsExtended,
    byte DataLength,
    IReadOnlyList<byte> Data);

internal sealed record GcUsbCanReceiveResult(
    uint NativeResult,
    IReadOnlyList<GcUsbCanFrame> Frames);

internal interface IGcUsbCanNativeApi : IDisposable
{
    uint Open(uint deviceType, int deviceIndex);
    uint Close(uint deviceType, int deviceIndex);
    uint ReadBoard(uint deviceType, int deviceIndex, out GcUsbCanBoardInfo board);
    uint Initialize(uint deviceType, int deviceIndex, int channelIndex, GcUsbCanInitNative configuration);
    uint ClearBuffer(uint deviceType, int deviceIndex, int channelIndex);
    uint Start(uint deviceType, int deviceIndex, int channelIndex);
    uint Reset(uint deviceType, int deviceIndex, int channelIndex);
    uint GetReceiveCount(uint deviceType, int deviceIndex, int channelIndex);
    GcUsbCanReceiveResult Receive(uint deviceType, int deviceIndex, int channelIndex, int capacity);
    uint Transmit(uint deviceType, int deviceIndex, int channelIndex, GcUsbCanFrame frame);
}
