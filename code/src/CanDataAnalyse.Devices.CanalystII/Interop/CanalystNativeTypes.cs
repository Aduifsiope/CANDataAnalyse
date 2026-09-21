using System.Runtime.InteropServices;

namespace CanDataAnalyse.Devices.CanalystII;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct CanalystBoardInfoNative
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
internal unsafe struct CanalystCanObjectNative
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
internal struct CanalystInitConfigNative
{
    public uint AcceptanceCode;
    public uint AcceptanceMask;
    public uint Reserved;
    public byte Filter;
    public byte Timing0;
    public byte Timing1;
    public byte Mode;
}
