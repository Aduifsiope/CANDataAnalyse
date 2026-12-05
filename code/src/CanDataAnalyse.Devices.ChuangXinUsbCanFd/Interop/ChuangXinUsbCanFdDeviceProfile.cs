namespace CanDataAnalyse.Devices.ChuangXinUsbCanFd;

internal sealed record ChuangXinUsbCanFdDeviceProfile(
    uint DeviceType,
    string ModelName,
    IReadOnlyList<int> ArbitrationBitrates,
    IReadOnlyList<int> DataBitrates,
    bool SupportsCanFd,
    bool SupportsTermination)
{
    public static ChuangXinUsbCanFdDeviceProfile UsbCanFd200U { get; } = new(
        DeviceType: 41,
        ModelName: "USBCANFD-200U",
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

    public static IReadOnlyList<ChuangXinUsbCanFdDeviceProfile> Supported { get; } =
        new[] { UsbCanFd200U };

    public static bool TryGet(uint deviceType, out ChuangXinUsbCanFdDeviceProfile profile)
    {
        profile = Supported.FirstOrDefault(item => item.DeviceType == deviceType)!;
        return profile is not null;
    }
}
