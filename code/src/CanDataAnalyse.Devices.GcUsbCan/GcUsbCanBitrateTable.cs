namespace CanDataAnalyse.Devices.GcUsbCan;

internal readonly record struct GcUsbCanBitTiming(byte Timing0, byte Timing1);

internal static class GcUsbCanBitrateTable
{
    private static readonly IReadOnlyDictionary<int, GcUsbCanBitTiming> Timings =
        new Dictionary<int, GcUsbCanBitTiming>
        {
            [5_000] = new(0xBF, 0xFF),
            [10_000] = new(0x31, 0x1C),
            [20_000] = new(0x18, 0x1C),
            [40_000] = new(0x87, 0xFF),
            [50_000] = new(0x09, 0x1C),
            [80_000] = new(0x83, 0xFF),
            [100_000] = new(0x04, 0x1C),
            [125_000] = new(0x03, 0x1C),
            [200_000] = new(0x81, 0xFA),
            [250_000] = new(0x01, 0x1C),
            [400_000] = new(0x80, 0xFA),
            [500_000] = new(0x00, 0x1C),
            [666_000] = new(0x80, 0xB6),
            [800_000] = new(0x00, 0x16),
            [1_000_000] = new(0x00, 0x14),
        };

    public static IReadOnlyCollection<int> Supported => Timings.Keys.ToArray();

    public static GcUsbCanBitTiming Get(int bitrate) => Timings[bitrate];
}
