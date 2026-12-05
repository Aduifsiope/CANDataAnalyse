using System.Globalization;

namespace CanDataAnalyse.Core.CsvTemplates;

internal readonly record struct CsvTimestampPatternParts(
    int? Year,
    int? Month,
    int? Day,
    int? Hour,
    int? Minute,
    int? Second,
    double FractionalSeconds,
    double? TotalSeconds,
    decimal? ExactFractionalSeconds = null,
    decimal? ExactTotalSeconds = null);

internal static class CsvTimestampPatternParser
{
    public static bool UsesExtendedTokens(string pattern) =>
        ContainsUnquotedToken(pattern, "u") || ContainsUnquotedToken(pattern, "X");

    public static bool ContainsUnquotedToken(string pattern, string token)
    {
        var quote = '\0';
        for (var index = 0; index < pattern.Length; index++)
        {
            var current = pattern[index];
            if (current == '\\')
            {
                index++;
                continue;
            }

            if (quote != '\0')
            {
                if (current == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (current is '\'' or '"')
            {
                quote = current;
                continue;
            }

            if (pattern.AsSpan(index).StartsWith(token.AsSpan(), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryParse(
        string value,
        string pattern,
        out CsvTimestampPatternParts parts)
    {
        var text = value.Trim();
        var textIndex = 0;
        var patternIndex = 0;
        int? year = null;
        int? month = null;
        int? day = null;
        int? hour = null;
        int? minute = null;
        int? second = null;
        double fractionalSeconds = 0;
        double? totalSeconds = null;
        decimal? exactFraction = 0;
        decimal? exactTotal = null;

        while (patternIndex < pattern.Length)
        {
            if (pattern[patternIndex] is '\'' or '"')
            {
                if (!TryMatchQuotedLiteral(text, pattern, ref textIndex, ref patternIndex))
                {
                    parts = default;
                    return false;
                }

                continue;
            }

            if (pattern[patternIndex] == '\\')
            {
                patternIndex++;
                if (patternIndex >= pattern.Length ||
                    !TryMatchLiteral(text, pattern[patternIndex], ref textIndex))
                {
                    parts = default;
                    return false;
                }

                patternIndex++;
                continue;
            }

            if (TryMatchFixedToken(pattern, patternIndex, "yyyy"))
            {
                if (!TryReadInt(text, ref textIndex, 4, out var parsed) || year is not null)
                {
                    parts = default;
                    return false;
                }

                year = parsed;
                patternIndex += 4;
                continue;
            }

            if (pattern[patternIndex] == 'M')
            {
                var width = TryMatchFixedToken(pattern, patternIndex, "MM") ? 2 : 1;
                var digits = width == 1 && textIndex + 1 < text.Length && char.IsAsciiDigit(text[textIndex + 1]) ? 2 : width;
                if (!TryReadInt(text, ref textIndex, digits, out var parsed) || month is not null)
                {
                    parts = default;
                    return false;
                }

                month = parsed;
                patternIndex += width;
                continue;
            }

            if (pattern[patternIndex] == 'd')
            {
                var width = TryMatchFixedToken(pattern, patternIndex, "dd") ? 2 : 1;
                var digits = width == 1 && textIndex + 1 < text.Length && char.IsAsciiDigit(text[textIndex + 1]) ? 2 : width;
                if (!TryReadInt(text, ref textIndex, digits, out var parsed) || day is not null)
                {
                    parts = default;
                    return false;
                }

                day = parsed;
                patternIndex += width;
                continue;
            }

            if (TryMatchFixedToken(pattern, patternIndex, "HH") ||
                TryMatchFixedToken(pattern, patternIndex, "hh"))
            {
                if (!TryReadInt(text, ref textIndex, 2, out var parsed) || hour is not null)
                {
                    parts = default;
                    return false;
                }

                hour = parsed;
                patternIndex += 2;
                continue;
            }

            if (TryMatchFixedToken(pattern, patternIndex, "mm"))
            {
                if (!TryReadInt(text, ref textIndex, 2, out var parsed) || minute is not null)
                {
                    parts = default;
                    return false;
                }

                minute = parsed;
                patternIndex += 2;
                continue;
            }

            if (TryMatchFixedToken(pattern, patternIndex, "ss"))
            {
                if (!TryReadInt(text, ref textIndex, 2, out var parsed) || second is not null)
                {
                    parts = default;
                    return false;
                }

                second = parsed;
                patternIndex += 2;
                continue;
            }

            var token = pattern[patternIndex];
            if (token is 'S' or 'f' or 'u' or 'X')
            {
                var tokenEnd = patternIndex + 1;
                while (tokenEnd < pattern.Length && pattern[tokenEnd] == token)
                {
                    tokenEnd++;
                }

                var tokenLength = tokenEnd - patternIndex;
                if (textIndex + tokenLength > text.Length)
                {
                    parts = default;
                    return false;
                }

                if (token == 'X')
                {
                    textIndex += tokenLength;
                }
                else if (!TryReadUnsigned(text, ref textIndex, tokenLength, out var parsed))
                {
                    parts = default;
                    return false;
                }
                else if (token == 'S')
                {
                    if (totalSeconds is not null)
                    {
                        parts = default;
                        return false;
                    }

                    totalSeconds = parsed;
                    exactTotal = parsed;
                }
                else if (token == 'f')
                {
                    fractionalSeconds += parsed / Math.Pow(10, tokenLength);
                    if (tokenLength > 28) exactFraction = null;
                    else
                    {
                        var divisor = 1m;
                        for (var i = 0; i < tokenLength; i++) divisor *= 10;
                        exactFraction += parsed / divisor;
                    }
                }
                else
                {
                    fractionalSeconds += parsed / 1_000_000d;
                    exactFraction += parsed / 1000000m;
                }

                patternIndex = tokenEnd;
                continue;
            }

            if (!TryMatchLiteral(text, pattern[patternIndex], ref textIndex))
            {
                parts = default;
                return false;
            }

            patternIndex++;
        }

        parts = new CsvTimestampPatternParts(
            year,
            month,
            day,
            hour,
            minute,
            second,
            fractionalSeconds,
            totalSeconds,
            exactFraction,
            exactTotal);
        return textIndex == text.Length;
    }

    private static bool TryMatchQuotedLiteral(
        string text,
        string pattern,
        ref int textIndex,
        ref int patternIndex)
    {
        var closingQuote = pattern.IndexOf(pattern[patternIndex], patternIndex + 1);
        if (closingQuote < 0)
        {
            return false;
        }

        var literal = pattern.AsSpan(patternIndex + 1, closingQuote - patternIndex - 1);
        if (textIndex + literal.Length > text.Length ||
            !text.AsSpan(textIndex, literal.Length).SequenceEqual(literal))
        {
            return false;
        }

        textIndex += literal.Length;
        patternIndex = closingQuote + 1;
        return true;
    }

    private static bool TryMatchLiteral(string text, char literal, ref int textIndex)
    {
        if (textIndex >= text.Length || text[textIndex] != literal)
        {
            return false;
        }

        textIndex++;
        return true;
    }

    private static bool TryReadInt(
        string text,
        ref int index,
        int length,
        out int value)
    {
        value = default;
        if (index + length > text.Length ||
            !int.TryParse(
                text.AsSpan(index, length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value))
        {
            return false;
        }

        index += length;
        return true;
    }

    private static bool TryReadUnsigned(
        string text,
        ref int index,
        int length,
        out ulong value)
    {
        value = default;
        if (index + length > text.Length ||
            !ulong.TryParse(
                text.AsSpan(index, length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value))
        {
            return false;
        }

        index += length;
        return true;
    }

    private static bool TryMatchFixedToken(string pattern, int index, string token) =>
        index + token.Length <= pattern.Length &&
        pattern.AsSpan(index, token.Length).SequenceEqual(token);
}
