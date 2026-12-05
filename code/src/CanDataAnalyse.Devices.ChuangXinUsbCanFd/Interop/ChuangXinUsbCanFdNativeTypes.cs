using System.Runtime.InteropServices;

namespace CanDataAnalyse.Devices.ChuangXinUsbCanFd;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ChuangXinUsbCanFdDeviceInfoNative
{
    public ushort HardwareVersion;
    public ushort FirmwareVersion;
    public ushort DriverVersion;
    public ushort InterfaceVersion;
    public ushort IrqNumber;
    public byte ChannelCount;
    public fixed byte SerialNumber[21];
    public fixed byte HardwareType[40];
    public fixed ushort Reserved[4];
}

[StructLayout(LayoutKind.Sequential)]
internal struct ChuangXinUsbCanFdVersionNative
{
    public byte Major;
    public byte Minor;
    public byte Patch;
    public byte Reserved;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ChuangXinUsbCanFdDeviceInfoExNative
{
    public ChuangXinUsbCanFdVersionNative HardwareVersion;
    public ChuangXinUsbCanFdVersionNative FirmwareVersion;
    public ChuangXinUsbCanFdVersionNative DriverVersion;
    public ChuangXinUsbCanFdVersionNative LibraryVersion;
    public fixed byte DeviceName[128];
    public fixed byte HardwareType[40];
    public fixed byte SerialNumber[20];
    public byte CanChannelCount;
    public byte LinChannelCount;
    public fixed byte Reserved[46];
    public ChuangXinUsbCanFdVersionNative DeviceInfoVersion;
}

[StructLayout(LayoutKind.Explicit, Size = 32)]
internal struct ChuangXinUsbCanFdChannelInitConfigNative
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
internal unsafe struct ChuangXinUsbCanFdFrameNative
{
    public uint CanId;
    public byte DataLength;
    public byte Padding;
    public byte Reserved0;
    public byte Reserved1;
    public fixed byte Data[8];
}

[StructLayout(LayoutKind.Sequential)]
internal struct ChuangXinUsbCanFdTransmitDataNative
{
    public ChuangXinUsbCanFdFrameNative Frame;
    public uint TransmitType;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ChuangXinUsbCanFdReceiveDataNative
{
    public ChuangXinUsbCanFdFrameNative Frame;
    public ulong Timestamp;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ChuangXinCanFdFrameNative
{
    public uint CanId;
    public byte DataLength;
    public byte Flags;
    public byte Reserved0;
    public byte Reserved1;
    public fixed byte Data[64];
}

[StructLayout(LayoutKind.Sequential)]
internal struct ChuangXinCanFdTransmitDataNative
{
    public ChuangXinCanFdFrameNative Frame;
    public uint TransmitType;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ChuangXinCanFdReceiveDataNative
{
    public ChuangXinCanFdFrameNative Frame;
    public ulong Timestamp;
}
