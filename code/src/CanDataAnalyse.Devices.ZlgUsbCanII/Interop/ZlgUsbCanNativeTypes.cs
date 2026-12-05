using System.Runtime.InteropServices;

namespace CanDataAnalyse.Devices.ZlgUsbCanII;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ZlgUsbCanDeviceInfoNative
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
internal struct ZlgUsbCanVersionNative
{
    public byte Major;
    public byte Minor;
    public byte Patch;
    public byte Reserved;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ZlgUsbCanDeviceInfoExNative
{
    public ZlgUsbCanVersionNative HardwareVersion;
    public ZlgUsbCanVersionNative FirmwareVersion;
    public ZlgUsbCanVersionNative DriverVersion;
    public ZlgUsbCanVersionNative LibraryVersion;
    public fixed byte DeviceName[128];
    public fixed byte HardwareType[40];
    public fixed byte SerialNumber[20];
    public byte CanChannelCount;
    public byte LinChannelCount;
    public fixed byte Reserved[46];
    public ZlgUsbCanVersionNative DeviceInfoVersion;
}

[StructLayout(LayoutKind.Explicit, Size = 32)]
internal struct ZlgUsbCanChannelInitConfigNative
{
    [FieldOffset(0)]
    public uint CanType;

    [FieldOffset(4)]
    public uint AcceptanceCode;

    [FieldOffset(8)]
    public uint AcceptanceMask;

    [FieldOffset(12)]
    public uint Reserved;

    [FieldOffset(16)]
    public byte CanFilter;

    [FieldOffset(17)]
    public byte Timing0;

    [FieldOffset(18)]
    public byte Timing1;

    [FieldOffset(19)]
    public byte CanMode;

    [FieldOffset(16)]
    public uint CanFdDataTiming;

    [FieldOffset(20)]
    public uint CanFdBrp;

    [FieldOffset(24)]
    public byte CanFdFilter;

    [FieldOffset(25)]
    public byte CanFdMode;

    [FieldOffset(28)]
    public uint CanFdReserved;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ZlgUsbCanFrameNative
{
    public uint CanId;
    public byte DataLength;
    public byte Padding;
    public byte Reserved0;
    public byte Reserved1;
    public fixed byte Data[8];
}

[StructLayout(LayoutKind.Sequential)]
internal struct ZlgUsbCanTransmitDataNative
{
    public ZlgUsbCanFrameNative Frame;
    public uint TransmitType;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ZlgUsbCanReceiveDataNative
{
    public ZlgUsbCanFrameNative Frame;
    public ulong Timestamp;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ZlgUsbCanFdFrameNative
{
    public uint CanId;
    public byte DataLength;
    public byte Flags;
    public byte Reserved0;
    public byte Reserved1;
    public fixed byte Data[64];
}

[StructLayout(LayoutKind.Sequential)]
internal struct ZlgUsbCanFdTransmitDataNative
{
    public ZlgUsbCanFdFrameNative Frame;
    public uint TransmitType;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ZlgUsbCanFdReceiveDataNative
{
    public ZlgUsbCanFdFrameNative Frame;
    public ulong Timestamp;
}
