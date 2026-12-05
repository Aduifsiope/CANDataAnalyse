namespace CanDataAnalyse.Devices.ZlgUsbCanII;

internal sealed record ZlgUsbCanDeviceProfile(
    uint DeviceType,
    string ModelName,
    string RuntimeComponent,
    byte ControllerType,
    string BitrateProperty,
    IReadOnlyList<int> ArbitrationBitrates,
    IReadOnlyList<int> DataBitrates,
    bool SupportsCanFd,
    bool SupportsTermination)
{
    public static ZlgUsbCanDeviceProfile UsbCanII { get; } = new(
        DeviceType: 4,
        ModelName: "USBCAN-II",
        RuntimeComponent: "USBCAN.dll",
        ControllerType: 0,
        BitrateProperty: "baud_rate",
        ArbitrationBitrates: new[]
        {
            10_000,
            20_000,
            50_000,
            100_000,
            125_000,
            250_000,
            500_000,
            800_000,
            1_000_000,
        },
        DataBitrates: Array.Empty<int>(),
        SupportsCanFd: false,
        SupportsTermination: false);

    public static ZlgUsbCanDeviceProfile UsbCanFd200U { get; } = new(
        DeviceType: 41,
        ModelName: "USBCANFD-200U",
        RuntimeComponent: "USBCANFD.dll",
        ControllerType: 1,
        BitrateProperty: "canfd_abit_baud_rate",
        ArbitrationBitrates: new[]
        {
            50_000,
            100_000,
            125_000,
            250_000,
            500_000,
            800_000,
            1_000_000,
        },
        DataBitrates: new[]
        {
            100_000,
            125_000,
            250_000,
            500_000,
            800_000,
            1_000_000,
            2_000_000,
            4_000_000,
            5_000_000,
        },
        SupportsCanFd: true,
        SupportsTermination: true);

    public static IReadOnlyList<ZlgUsbCanDeviceProfile> Supported { get; } =
        new[] { UsbCanII, UsbCanFd200U };

    public static bool TryGet(uint deviceType, out ZlgUsbCanDeviceProfile profile)
    {
        profile = Supported.FirstOrDefault(item => item.DeviceType == deviceType)!;
        return profile is not null;
    }
}
