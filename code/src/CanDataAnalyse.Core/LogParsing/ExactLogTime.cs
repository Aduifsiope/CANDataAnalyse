using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace CanDataAnalyse.Core.LogParsing;

internal static partial class ExactLogTime
{
    public static bool TryAdd(decimal first, decimal second, out decimal sum)
    {
        sum = 0;
        try { sum = checked(first + second); }
        catch (OverflowException) { return false; }
        return Scaled(sum) == Scaled(first) + Scaled(second);
    }

    private static BigInteger Scaled(decimal value)
    {
        var bits = decimal.GetBits(value);
        var integer = (BigInteger)(uint)bits[0] + ((BigInteger)(uint)bits[1] << 32) + ((BigInteger)(uint)bits[2] << 64);
        integer *= BigInteger.Pow(10, 28 - ((bits[3] >> 16) & 0xFF));
        return bits[3] < 0 ? -integer : integer;
    }

    public static bool TryNumber(ReadOnlySpan<char> text, out decimal value)
    {
        text = text.Trim();
        value = 0;
        if (text.Length > 128 || !decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return false;
        var match = NumberRegex().Match(text.ToString());
        if (!match.Success || !int.TryParse(match.Groups["exponent"].Success ? match.Groups["exponent"].Value : "0",
                NumberStyles.Integer, CultureInfo.InvariantCulture, out var exponent) || Math.Abs((long)exponent) > 128)
            return false;
        var digits = match.Groups["whole"].Value + match.Groups["fraction"].Value;
        if (digits.Length == 0) return false;
        var source = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
        var bits = decimal.GetBits(Math.Abs(value));
        var represented = (BigInteger)(uint)bits[0] + ((BigInteger)(uint)bits[1] << 32) + ((BigInteger)(uint)bits[2] << 64);
        var sourceScale = match.Groups["fraction"].Length - exponent;
        var storedScale = (bits[3] >> 16) & 0xFF;
        return sourceScale >= storedScale
            ? source == represented * BigInteger.Pow(10, sourceScale - storedScale)
            : source * BigInteger.Pow(10, storedScale - sourceScale) == represented;
    }

    [GeneratedRegex(@"^[+-]?(?<whole>\d*)(?:\.(?<fraction>\d*))?(?:[eE](?<exponent>[+-]?\d+))?$")]
    private static partial Regex NumberRegex();
}
