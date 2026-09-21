namespace CanDataAnalyse.Devices.CanalystII;

internal readonly record struct CanalystBitTiming(byte Timing0, byte Timing1);

internal static class CanalystIIBitrateTable
{
    private static readonly IReadOnlyDictionary<int, CanalystBitTiming> Timings =
        new Dictionary<int, CanalystBitTiming>
        {
            [20_000] = new(0x18, 0x1C),
            [33_333] = new(0x09, 0x6F),
            [40_000] = new(0x87, 0xFF),
            [50_000] = new(0x09, 0x1C),
            [66_666] = new(0x04, 0x6F),
            [80_000] = new(0x83, 0xFF),
            [83_333] = new(0x03, 0x6F),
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

    public static CanalystBitTiming Get(int bitrate) =>
        Timings.TryGetValue(bitrate, out var timing)
            ? timing
            : throw new ArgumentOutOfRangeException(
                nameof(bitrate),
                bitrate,
                "The bitrate is not listed by the CANalyst-II SDK.");
}
