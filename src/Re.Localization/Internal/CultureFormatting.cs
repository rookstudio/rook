using System.Globalization;
using System.Numerics;

namespace Re.Localization;

/// <summary>Locale-aware formatting for the whitelisted number, date and time styles using only
/// BCL formatting primitives and culture data. Number styles map to standard numeric format
/// strings (<c>integer</c> = N0, <c>decimal</c> = N, <c>percent</c> = P). Date styles map to
/// culture date patterns: short uses ShortDatePattern; medium and long use the platform's
/// weekday-free long-date pattern (with an abbreviated month for medium), preserving locale
/// literals attached to date fields and falling back to weekday removal when no compatible
/// weekday-free pattern exists; full uses the culture's LongDatePattern. Time styles map to
/// culture time patterns: short uses ShortTimePattern; medium uses LongTimePattern; long and full
/// add 3 or 7 fractional-second digits after the seconds token.</summary>
internal static class CultureFormatting
{
    internal static bool TryFormatNumber(string style, object value, CultureInfo culture, out string text)
    {
        if (!IsSupportedNumber(value))
        {
            text = string.Empty;
            return false;
        }

        var format = style switch
        {
            FormatStyles.NumberInteger => "N0",
            FormatStyles.NumberDecimal => "N",
            FormatStyles.NumberPercent => "P",
            _ => "N",
        };
        text = ((IFormattable)value).ToString(format, culture) ?? string.Empty;
        return true;
    }

    internal static bool TryFormatDate(string style, object value, CultureInfo culture, out string text)
    {
        var pattern = GetDatePattern(style, culture);
        switch (value)
        {
            case DateTime dateTime:
                text = dateTime.ToString(pattern, culture);
                return true;
            case DateTimeOffset offset:
                text = offset.ToString(pattern, culture);
                return true;
            case DateOnly date:
                text = date.ToString(pattern, culture);
                return true;
            default:
                text = string.Empty;
                return false;
        }
    }

    internal static bool TryFormatTime(string style, object value, CultureInfo culture, out string text)
    {
        var pattern = GetTimePattern(style, culture);
        switch (value)
        {
            case DateTime dateTime:
                text = dateTime.ToString(pattern, culture);
                return true;
            case DateTimeOffset offset:
                text = offset.ToString(pattern, culture);
                return true;
            case TimeOnly time:
                text = time.ToString(pattern, culture);
                return true;
            default:
                text = string.Empty;
                return false;
        }
    }

    internal static bool IsSupportedNumber(object value)
    {
        switch (value)
        {
            case byte:
            case sbyte:
            case short:
            case ushort:
            case int:
            case uint:
            case long:
            case ulong:
            case nint:
            case nuint:
            case decimal:
            case BigInteger:
            case Int128:
            case UInt128:
                return true;
            case float single:
                return float.IsFinite(single);
            case double doubleValue:
                return double.IsFinite(doubleValue);
            case Half half:
                return Half.IsFinite(half);
            default:
                return false;
        }
    }

    private static string GetDatePattern(string style, CultureInfo culture)
    {
        var format = culture.DateTimeFormat;
        return style switch
        {
            FormatStyles.DateShort => format.ShortDatePattern,
            FormatStyles.DateMedium => ReplaceMonthToken(GetLongDateWithoutWeekday(culture), "MMM", culture),
            FormatStyles.DateLong => GetLongDateWithoutWeekday(culture),
            FormatStyles.DateFull => format.LongDatePattern,
            _ => format.LongDatePattern,
        };
    }

    private static string GetLongDateWithoutWeekday(CultureInfo culture)
    {
        var format = culture.DateTimeFormat;
        var fullPattern = format.LongDatePattern;
        try
        {
            foreach (var candidate in format.GetAllDateTimePatterns('D'))
            {
                if (IsCompatibleNoWeekdayPattern(fullPattern, candidate))
                {
                    return candidate;
                }
            }
        }
        catch (ArgumentException)
        {
        }
        catch (NotSupportedException)
        {
        }

        return RemoveWeekday(fullPattern);
    }

    private static bool IsCompatibleNoWeekdayPattern(string fullPattern, string candidate)
    {
        if (FindTokenRun(candidate, 'd', minimumLength: 3).Start >= 0)
        {
            return false;
        }

        if (!string.Equals(
                GetDateFieldSignature(fullPattern, skipWeekday: true),
                GetDateFieldSignature(candidate, skipWeekday: false),
                StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var character in fullPattern)
        {
            if (character > '\u007F'
                && char.IsLetter(character)
                && !candidate.Contains(character))
            {
                return false;
            }
        }

        return true;
    }

    private static string GetDateFieldSignature(string pattern, bool skipWeekday)
    {
        var builder = new System.Text.StringBuilder();
        var index = 0;
        while (index < pattern.Length)
        {
            var character = pattern[index];
            if (character == '\\')
            {
                index += index + 1 < pattern.Length ? 2 : 1;
                continue;
            }

            if (character is '\'' or '"')
            {
                index = SkipQuotedLiteral(pattern, index, pattern.Length);
                continue;
            }

            if (character == '%')
            {
                index++;
                continue;
            }

            if (IsDateFieldToken(character))
            {
                var start = index;
                while (index < pattern.Length && pattern[index] == character)
                {
                    index++;
                }

                if (skipWeekday && character == 'd' && index - start >= 3)
                {
                    continue;
                }

                builder.Append(character);
                continue;
            }

            index++;
        }

        return builder.ToString();
    }

    private static string GetTimePattern(string style, CultureInfo culture)
    {
        var format = culture.DateTimeFormat;
        return style switch
        {
            FormatStyles.DateShort => format.ShortTimePattern,
            FormatStyles.DateMedium => format.LongTimePattern,
            FormatStyles.DateLong => InsertFraction(format.LongTimePattern, "fff", culture),
            FormatStyles.DateFull => InsertFraction(format.LongTimePattern, "fffffff", culture),
            _ => format.LongTimePattern,
        };
    }

    private static string RemoveWeekday(string pattern)
    {
        var weekday = FindTokenRun(pattern, 'd', minimumLength: 3);
        if (weekday.Start < 0)
        {
            return pattern;
        }

        var tokenStart = weekday.Start;
        var tokenEnd = weekday.Start + weekday.Length;
        var previousTokenEnd = FindPreviousDateTokenEnd(pattern, tokenStart);
        var nextTokenStart = FindNextDateTokenStart(pattern, tokenEnd);
        if (previousTokenEnd < 0 && nextTokenStart < 0)
        {
            return pattern;
        }

        string result;
        if (nextTokenStart >= 0)
        {
            // Leading or middle weekday: remove the weekday and only separator/punctuation
            // or connector text attached to it. Literal words attached to the following date
            // field (for example Dzongkha སྤྱི་ལོ་ before yyyy, Ngiemboon 'lyɛ'̌ʼ before d, or
            // Pashto د before yyyy) stay intact.
            var keptStart = FindLiteralAttachedToNextFieldStart(pattern, tokenEnd, nextTokenStart);
            result = string.Concat(pattern.AsSpan(0, tokenStart), pattern.AsSpan(keptStart));
        }
        else
        {
            // Trailing weekday: remove the weekday and any weekday suffix literals (for
            // example Mongolian 'garag'), then consume adjacent separators back to the
            // preceding date field. Date-suffix periods and closing brackets/quotes are
            // preserved while commas, dashes and whitespace are removed.
            var removeEnd = pattern.Length;
            var removeStart = tokenStart;
            while (removeStart > previousTokenEnd && IsTrailingSeparator(pattern[removeStart - 1]))
            {
                removeStart--;
            }

            result = pattern.Remove(removeStart, removeEnd - removeStart);
        }

        var start = 0;
        while (start < result.Length && char.IsWhiteSpace(result[start]))
        {
            start++;
        }

        var end = result.Length;
        while (end > start && char.IsWhiteSpace(result[end - 1]))
        {
            end--;
        }

        return end == start ? pattern : result[start..end];
    }

    private static int FindLiteralAttachedToNextFieldStart(string pattern, int bridgeStart, int bridgeEnd)
    {
        var index = bridgeStart;
        if (index < bridgeEnd && !IsBridgeBoundary(pattern[index]))
        {
            while (index < bridgeEnd && !IsBridgeBoundary(pattern[index]))
            {
                index++;
            }
        }

        while (index < bridgeEnd && IsTrailingSeparator(pattern[index]))
        {
            index++;
        }

        return index;
    }

    private static bool IsBridgeBoundary(char character) =>
        char.IsWhiteSpace(character)
        || char.IsSeparator(character)
        || char.IsPunctuation(character);

    private static int FindPreviousDateTokenEnd(string pattern, int beforeIndex)
    {
        var index = 0;
        var lastEnd = -1;
        while (index < beforeIndex)
        {
            var character = pattern[index];
            if (character == '\\')
            {
                index += index + 1 < beforeIndex ? 2 : 1;
                continue;
            }

            if (character is '\'' or '"')
            {
                index = SkipQuotedLiteral(pattern, index, beforeIndex);
                continue;
            }

            if (character == '%')
            {
                index++;
                continue;
            }

            if (IsDateFieldToken(character))
            {
                var start = index;
                while (index < beforeIndex && pattern[index] == character)
                {
                    index++;
                }

                if (index > start)
                {
                    lastEnd = index;
                }

                continue;
            }

            index++;
        }

        return lastEnd;
    }

    private static int FindNextDateTokenStart(string pattern, int fromIndex)
    {
        var index = fromIndex;
        while (index < pattern.Length)
        {
            var character = pattern[index];
            if (character == '\\')
            {
                index += index + 1 < pattern.Length ? 2 : 1;
                continue;
            }

            if (character is '\'' or '"')
            {
                index = SkipQuotedLiteral(pattern, index, pattern.Length);
                continue;
            }

            if (character == '%')
            {
                index++;
                continue;
            }

            if (IsDateFieldToken(character))
            {
                return index;
            }

            index++;
        }

        return -1;
    }

    private static bool IsDateFieldToken(char character) => character is 'y' or 'M' or 'd';

    private static bool IsTrailingSeparator(char character)
    {
        if (char.IsWhiteSpace(character) || char.IsSeparator(character))
        {
            return true;
        }

        var category = char.GetUnicodeCategory(character);
        return (category is UnicodeCategory.OtherPunctuation
                or UnicodeCategory.DashPunctuation
                or UnicodeCategory.ConnectorPunctuation)
            && character is not ('.' or '。' or '\'' or '"');
    }

    private static int SkipQuotedLiteral(string pattern, int quoteIndex, int limit)
    {
        var quote = pattern[quoteIndex];
        var index = quoteIndex + 1;
        while (index < limit)
        {
            if (pattern[index] == quote)
            {
                if (index + 1 < limit && pattern[index + 1] == quote)
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

            index++;
        }

        return limit;
    }

    private static string ReplaceMonthToken(string pattern, string replacement, CultureInfo culture)
    {
        var run = FindTokenRun(pattern, 'M', minimumLength: 1);
        if (run.Start < 0)
        {
            return pattern;
        }

        var end = run.Start + run.Length;
        var removeAfter = run.Length <= 2
            ? FindDuplicatedMonthSuffix(pattern, end, culture)
            : 0;
        return string.Concat(
            pattern.AsSpan(0, run.Start),
            replacement,
            pattern.AsSpan(end + removeAfter));
    }

    private static int FindDuplicatedMonthSuffix(string pattern, int start, CultureInfo culture)
    {
        var abbreviated = new DateTime(2024, 12, 31).ToString("MMM", culture);
        if (abbreviated.Length == 0)
        {
            return 0;
        }

        if (start < pattern.Length && pattern[start] is '\'' or '"')
        {
            var quote = pattern[start];
            var close = start + 1;
            while (close < pattern.Length && pattern[close] != quote)
            {
                close++;
            }

            if (close < pattern.Length)
            {
                var quoted = pattern.AsSpan(start + 1, close - start - 1);
                if (IsNonAsciiLetter(quoted)
                    && abbreviated.AsSpan().EndsWith(quoted, StringComparison.Ordinal))
                {
                    return close - start + 1;
                }
            }
        }

        var maximum = Math.Min(4, Math.Min(abbreviated.Length, pattern.Length - start));
        for (var length = maximum; length >= 1; length--)
        {
            var suffix = abbreviated.AsSpan(abbreviated.Length - length);
            if (IsNonAsciiLetter(suffix)
                && pattern.AsSpan(start, length).SequenceEqual(suffix))
            {
                return length;
            }
        }

        return 0;
    }

    private static bool IsNonAsciiLetter(ReadOnlySpan<char> value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character <= '\u007F' || !char.IsLetter(character))
            {
                return false;
            }
        }

        return true;
    }

    private static string InsertFraction(string pattern, string fraction, CultureInfo culture)
    {
        var run = FindTokenRun(pattern, 's', minimumLength: 2);
        if (run.Start < 0)
        {
            run = FindTokenRun(pattern, 's', minimumLength: 1);
        }

        if (run.Start < 0)
        {
            run = FindTokenRun(pattern, 'm', minimumLength: 2);
        }

        if (run.Start < 0)
        {
            return pattern;
        }

        var separator = culture.NumberFormat.NumberDecimalSeparator;
        if (string.IsNullOrEmpty(separator))
        {
            separator = ".";
        }

        var literal = "'" + separator.Replace("'", "''", StringComparison.Ordinal) + "'";
        var insertAt = run.Start + run.Length;
        return string.Concat(pattern.AsSpan(0, insertAt), literal, fraction, pattern.AsSpan(insertAt));
    }

    private static (int Start, int Length) FindTokenRun(string pattern, char token, int minimumLength)
    {
        var index = 0;
        while (index < pattern.Length)
        {
            var character = pattern[index];
            if (character == '\\')
            {
                index += index + 1 < pattern.Length ? 2 : 1;
                continue;
            }

            if (character is '\'' or '"')
            {
                var quote = character;
                index++;
                while (index < pattern.Length)
                {
                    if (pattern[index] == quote)
                    {
                        if (index + 1 < pattern.Length && pattern[index + 1] == quote)
                        {
                            index += 2;
                            continue;
                        }

                        index++;
                        break;
                    }

                    index++;
                }

                continue;
            }

            if (character == '%')
            {
                index++;
                continue;
            }

            if (character == token)
            {
                var start = index;
                while (index < pattern.Length && pattern[index] == token)
                {
                    index++;
                }

                if (index - start >= minimumLength)
                {
                    return (start, index - start);
                }

                continue;
            }

            index++;
        }

        return (-1, 0);
    }
}
