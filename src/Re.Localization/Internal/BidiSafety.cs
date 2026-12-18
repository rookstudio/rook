using System.Globalization;
using System.Text;

namespace Re.Localization;

/// <summary>Bounded, deterministic protection for untrusted interpolated argument text.</summary>
/// <remarks>Catalog templates reject all Unicode bidi format controls at parse time. Argument
/// values are never rejected: any bidi control inside a value is replaced with U+FFFD, and the
/// value is wrapped in a Unicode first-strong isolate (<c>U+2068 ... U+2069</c>) when its strong
/// direction could conflict with the message base direction or when a control was neutralized.
/// The check is linear in the argument length, produces at most one isolate pair per argument, and
/// uses only vendored Unicode bidi strong-character ranges plus BCL culture direction.</remarks>
internal static class BidiSafety
{
    internal const char FirstStrongIsolate = '\u2068';
    internal const char LeftToRightIsolate = '\u2066';
    internal const char RightToLeftIsolate = '\u2067';
    internal const char PopDirectionalIsolate = '\u2069';
    internal const char ReplacementCharacter = '\uFFFD';

    // Sorted, non-overlapping Unicode 16.0 strong right-to-left (bidi classes R and AL) code point
    // ranges derived from Unicode bidirectional data (Unicode-3.0); each pair is start/end inclusive.
    private static readonly int[] RtlStrongRanges =
    [
        0x05BE, 0x05BE, 0x05C0, 0x05C0, 0x05C3, 0x05C3, 0x05C6, 0x05C6,
        0x05D0, 0x05EA, 0x05EF, 0x05F4, 0x0608, 0x0608, 0x060B, 0x060B,
        0x060D, 0x060D, 0x061B, 0x064A, 0x066D, 0x066F, 0x0671, 0x06D5,
        0x06E5, 0x06E6, 0x06EE, 0x06EF, 0x06FA, 0x070D, 0x070F, 0x0710,
        0x0712, 0x072F, 0x074D, 0x07A5, 0x07B1, 0x07B1, 0x07C0, 0x07EA,
        0x07F4, 0x07F5, 0x07FA, 0x07FA, 0x07FE, 0x0815, 0x081A, 0x081A,
        0x0824, 0x0824, 0x0828, 0x0828, 0x0830, 0x083E, 0x0840, 0x0858,
        0x085E, 0x085E, 0x0860, 0x086A, 0x0870, 0x088E, 0x08A0, 0x08C9,
        0x200F, 0x200F, 0xFB1D, 0xFB1D, 0xFB1F, 0xFB28, 0xFB2A, 0xFB36,
        0xFB38, 0xFB3C, 0xFB3E, 0xFB3E, 0xFB40, 0xFB41, 0xFB43, 0xFB44,
        0xFB46, 0xFBC2, 0xFBD3, 0xFD3D, 0xFD50, 0xFD8F, 0xFD92, 0xFDC7,
        0xFDF0, 0xFDFC, 0xFE70, 0xFE74, 0xFE76, 0xFEFC, 0x10800, 0x10805,
        0x10808, 0x10808, 0x1080A, 0x10835, 0x10837, 0x10838, 0x1083C, 0x1083C,
        0x1083F, 0x10855, 0x10857, 0x1089E, 0x108A7, 0x108AF, 0x108E0, 0x108F2,
        0x108F4, 0x108F5, 0x108FB, 0x1091B, 0x10920, 0x10939, 0x1093F, 0x1093F,
        0x10980, 0x109B7, 0x109BC, 0x109CF, 0x109D2, 0x10A00, 0x10A10, 0x10A13,
        0x10A15, 0x10A17, 0x10A19, 0x10A35, 0x10A40, 0x10A48, 0x10A50, 0x10A58,
        0x10A60, 0x10A9F, 0x10AC0, 0x10AE4, 0x10AEB, 0x10AF6, 0x10B00, 0x10B35,
        0x10B40, 0x10B55, 0x10B58, 0x10B72, 0x10B78, 0x10B91, 0x10B99, 0x10B9C,
        0x10BA9, 0x10BAF, 0x10C00, 0x10C48, 0x10C80, 0x10CB2, 0x10CC0, 0x10CF2,
        0x10CFA, 0x10D23, 0x10D4A, 0x10D65, 0x10D6F, 0x10D85, 0x10D8E, 0x10D8F,
        0x10E80, 0x10EA9, 0x10EAD, 0x10EAD, 0x10EB0, 0x10EB1, 0x10EC2, 0x10EC4,
        0x10F00, 0x10F27, 0x10F30, 0x10F45, 0x10F51, 0x10F59, 0x10F70, 0x10F81,
        0x10F86, 0x10F89, 0x10FB0, 0x10FCB, 0x10FE0, 0x10FF6, 0x1E800, 0x1E8C4,
        0x1E8C7, 0x1E8CF, 0x1E900, 0x1E943, 0x1E94B, 0x1E94B, 0x1E950, 0x1E959,
        0x1E95E, 0x1E95F, 0x1EC71, 0x1ECB4, 0x1ED01, 0x1ED3D, 0x1EE00, 0x1EE03,
        0x1EE05, 0x1EE1F, 0x1EE21, 0x1EE22, 0x1EE24, 0x1EE24, 0x1EE27, 0x1EE27,
        0x1EE29, 0x1EE32, 0x1EE34, 0x1EE37, 0x1EE39, 0x1EE39, 0x1EE3B, 0x1EE3B,
        0x1EE42, 0x1EE42, 0x1EE47, 0x1EE47, 0x1EE49, 0x1EE49, 0x1EE4B, 0x1EE4B,
        0x1EE4D, 0x1EE4F, 0x1EE51, 0x1EE52, 0x1EE54, 0x1EE54, 0x1EE57, 0x1EE57,
        0x1EE59, 0x1EE59, 0x1EE5B, 0x1EE5B, 0x1EE5D, 0x1EE5D, 0x1EE5F, 0x1EE5F,
        0x1EE61, 0x1EE62, 0x1EE64, 0x1EE64, 0x1EE67, 0x1EE6A, 0x1EE6C, 0x1EE72,
        0x1EE74, 0x1EE77, 0x1EE79, 0x1EE7C, 0x1EE7E, 0x1EE7E, 0x1EE80, 0x1EE89,
        0x1EE8B, 0x1EE9B, 0x1EEA1, 0x1EEA3, 0x1EEA5, 0x1EEA9, 0x1EEAB, 0x1EEBB,
    ];

    internal static bool IsBidiControl(char character) =>
        character is '\u200e' or '\u200f' or '\u061c'
        || character is >= '\u202a' and <= '\u202e'
        || character is >= '\u2066' and <= '\u2069';

    internal static bool IsRightToLeftLocale(string? localeTag)
    {
        foreach (var candidate in CldrLocaleTag.GetCandidates(localeTag))
        {
            try
            {
                return CultureInfo.GetCultureInfo(candidate).TextInfo.IsRightToLeft;
            }
            catch (CultureNotFoundException)
            {
            }
            catch (ArgumentException)
            {
            }
        }

        return false;
    }

    internal static string Protect(string text, bool baseRightToLeft)
    {
        if (text.Length == 0)
        {
            return text;
        }

        var sanitized = Sanitize(text, out var hadControl);
        ClassifyStrong(sanitized, out var hasLeftToRight, out var hasRightToLeft);
        var needsIsolation = hadControl || (baseRightToLeft ? hasLeftToRight : hasRightToLeft);
        if (!needsIsolation)
        {
            return sanitized;
        }

        return Wrap(sanitized, FirstStrongIsolate);
    }

    /// <summary>Protects text produced by trusted BCL/culture formatting (number, date and time
    /// output). Legitimate bidi marks emitted by platform culture data are preserved; only an
    /// isolate wrapper is added when the formatted output's strong direction conflicts with the
    /// message base direction.</summary>
    internal static string ProtectFormatted(string text, bool baseRightToLeft)
    {
        if (text.Length == 0)
        {
            return text;
        }

        ClassifyStrong(text, out var hasLeftToRight, out var hasRightToLeft);
        var needsIsolation = baseRightToLeft ? hasLeftToRight : hasRightToLeft;
        return needsIsolation ? Wrap(text, FirstStrongIsolate) : text;
    }

    internal static string Isolate(string text, bool rightToLeft)
    {
        if (text.Length == 0)
        {
            return text;
        }

        return Wrap(text, rightToLeft ? RightToLeftIsolate : LeftToRightIsolate);
    }

    internal static string Sanitize(string text, out bool hadBidiControl)
    {
        var firstControl = -1;
        for (var index = 0; index < text.Length; index++)
        {
            if (IsBidiControl(text[index]))
            {
                firstControl = index;
                break;
            }
        }

        if (firstControl < 0)
        {
            hadBidiControl = false;
            return text;
        }

        hadBidiControl = true;
        var builder = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            builder.Append(IsBidiControl(character) ? ReplacementCharacter : character);
        }

        return builder.ToString();
    }

    internal static void ClassifyStrong(string text, out bool hasLeftToRight, out bool hasRightToLeft)
    {
        hasLeftToRight = false;
        hasRightToLeft = false;
        var index = 0;
        while (index < text.Length)
        {
            if (Rune.TryGetRuneAt(text, index, out var rune))
            {
                if (IsRightToLeftStrong(rune.Value))
                {
                    hasRightToLeft = true;
                }
                else if (Rune.IsLetter(rune))
                {
                    hasLeftToRight = true;
                }

                index += rune.Utf16SequenceLength;
            }
            else
            {
                index++;
            }

            if (hasLeftToRight && hasRightToLeft)
            {
                return;
            }
        }
    }

    private static string Wrap(string text, char initiator)
    {
        var builder = new StringBuilder(text.Length + 2);
        builder.Append(initiator).Append(text).Append(PopDirectionalIsolate);
        return builder.ToString();
    }

    private static bool IsRightToLeftStrong(int codePoint)
    {
        var low = 0;
        var high = (RtlStrongRanges.Length / 2) - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            var start = RtlStrongRanges[middle * 2];
            var end = RtlStrongRanges[(middle * 2) + 1];
            if (codePoint < start)
            {
                high = middle - 1;
            }
            else if (codePoint > end)
            {
                low = middle + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }
}
