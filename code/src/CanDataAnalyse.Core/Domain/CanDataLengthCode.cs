namespace CanDataAnalyse.Core.Domain;

internal static class CanDataLengthCode
{
    private static readonly int[] Lengths =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 12, 16, 20, 24, 32, 48, 64
    ];

    public static bool TryGetDataLength(int dlcCode, out int dataLength)
    {
        if ((uint)dlcCode >= Lengths.Length)
        {
            dataLength = 0;
            return false;
        }

        dataLength = Lengths[dlcCode];
        return true;
    }
}
