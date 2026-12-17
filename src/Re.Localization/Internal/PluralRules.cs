namespace Re.Localization;

/// <summary>Selects CLDR cardinal plural categories for localized messages. Exact CLDR rules are
/// implemented for the supported language set: <c>ar</c>, <c>be</c>, <c>bg</c>, <c>bn</c>,
/// <c>bs</c>, <c>ca</c>, <c>cs</c>, <c>de</c>, <c>el</c>, <c>en</c>, <c>es</c>, <c>et</c>,
/// <c>fi</c>, <c>fr</c>, <c>gl</c>, <c>hi</c>, <c>hr</c>, <c>hu</c>, <c>id</c>, <c>ig</c>,
/// <c>ii</c>, <c>it</c>, <c>ja</c>, <c>km</c>, <c>ko</c>, <c>lo</c>, <c>ms</c>, <c>my</c>,
/// <c>nb</c>, <c>nl</c>, <c>no</c>, <c>pl</c>, <c>pt</c>, <c>pt-PT</c>, <c>ru</c>, <c>sk</c>,
/// <c>sl</c>, <c>sr</c>, <c>sv</c>, <c>th</c>, <c>uk</c>, <c>vi</c>, <c>wo</c>, <c>yo</c> and
/// <c>zh</c>. Unsupported or undetermined locales always select <c>other</c> instead of
/// silently falling back to English rules. Trailing decimal zeros are visible fraction digits
/// (<c>v</c>), and compact decimal exponents are not represented (<c>e = 0</c>).</summary>
internal static class PluralRules
{
    private static readonly HashSet<string> OtherOnlyLanguages = new(StringComparer.Ordinal)
    {
        "id", "ig", "ii", "ja", "km", "ko", "lo", "ms", "my", "th", "wo", "yo", "zh",
    };

    private static readonly HashSet<string> OneIOneOtherLanguages = new(StringComparer.Ordinal)
    {
        "de", "en", "et", "fi", "nl", "sv",
    };

    private static readonly HashSet<string> OneNOneOtherLanguages = new(StringComparer.Ordinal)
    {
        "bg", "el", "hu", "nb", "no",
    };

    private static readonly HashSet<string> OneIWithMillionManyLanguages = new(StringComparer.Ordinal)
    {
        "ca", "gl", "it",
    };

    private static readonly HashSet<string> OneZeroOrNOneLanguages = new(StringComparer.Ordinal)
    {
        "bn", "hi", "vi",
    };

    private static readonly HashSet<string> SlavicManyLanguages = new(StringComparer.Ordinal)
    {
        "ru", "uk",
    };

    private static readonly HashSet<string> SlavicFractionLanguages = new(StringComparer.Ordinal)
    {
        "bs", "hr", "sr",
    };

    internal static string Select(string? localeTag, decimal number)
    {
        try
        {
            var operands = new PluralOperands(number);
            var language = GetLanguage(localeTag);
            if (language.Length == 0 || OtherOnlyLanguages.Contains(language))
            {
                return "other";
            }

            if (OneIOneOtherLanguages.Contains(language))
            {
                return IsOneIAndVZero(operands) ? "one" : "other";
            }

            if (OneNOneOtherLanguages.Contains(language))
            {
                return operands.N == 1m ? "one" : "other";
            }

            if (OneIWithMillionManyLanguages.Contains(language))
            {
                return SelectOneIWithMillionMany(operands);
            }

            if (OneZeroOrNOneLanguages.Contains(language))
            {
                return operands.I == 0m || operands.N == 1m ? "one" : "other";
            }

            if (SlavicManyLanguages.Contains(language))
            {
                return SelectSlavicMany(operands);
            }

            if (SlavicFractionLanguages.Contains(language))
            {
                return SelectSlavicFraction(operands);
            }

            return language switch
            {
                "fr" => SelectFrenchLike(operands),
                "pt" => IsPortugalPortuguese(localeTag)
                    ? SelectOneIWithMillionMany(operands)
                    : SelectFrenchLike(operands),
                "es" => SelectSpanish(operands),
                "be" => SelectBelarusian(operands),
                "pl" => SelectPolish(operands),
                "cs" or "sk" => SelectCzechSlovak(operands),
                "ar" => SelectArabic(operands),
                "sl" => SelectSlovenian(operands),
                _ => "other",
            };
        }
        catch (OverflowException)
        {
            return "other";
        }
    }

    private static bool IsOneIAndVZero(in PluralOperands operands) =>
        operands.I == 1m && operands.V == 0;

    private static bool HasMillionMany(in PluralOperands operands) =>
        operands.I != 0m && operands.I % 1_000_000m == 0m && operands.V == 0;

    private static string SelectFrenchLike(in PluralOperands operands)
    {
        if (operands.I is 0m or 1m)
        {
            return "one";
        }

        return HasMillionMany(operands) ? "many" : "other";
    }

    private static string SelectOneIWithMillionMany(in PluralOperands operands)
    {
        if (IsOneIAndVZero(operands))
        {
            return "one";
        }

        return HasMillionMany(operands) ? "many" : "other";
    }

    private static string SelectSpanish(in PluralOperands operands)
    {
        if (operands.N == 1m)
        {
            return "one";
        }

        return HasMillionMany(operands) ? "many" : "other";
    }

    private static string SelectSlavicMany(in PluralOperands operands)
    {
        if (operands.V != 0)
        {
            return "other";
        }

        var mod10 = operands.I % 10m;
        var mod100 = operands.I % 100m;
        if (mod10 == 1m && mod100 != 11m)
        {
            return "one";
        }

        if (mod10 is >= 2m and <= 4m && (mod100 < 12m || mod100 > 14m))
        {
            return "few";
        }

        if (mod10 == 0m || (mod10 is >= 5m and <= 9m) || (mod100 is >= 11m and <= 14m))
        {
            return "many";
        }

        return "other";
    }

    private static string SelectSlavicFraction(in PluralOperands operands)
    {
        if (operands.V == 0)
        {
            var iMod10 = operands.I % 10m;
            var iMod100 = operands.I % 100m;
            if (iMod10 == 1m && iMod100 != 11m)
            {
                return "one";
            }

            if (iMod10 is >= 2m and <= 4m && (iMod100 < 12m || iMod100 > 14m))
            {
                return "few";
            }
        }

        var fMod10 = operands.F % 10m;
        var fMod100 = operands.F % 100m;
        if (fMod10 == 1m && fMod100 != 11m)
        {
            return "one";
        }

        if (fMod10 is >= 2m and <= 4m && (fMod100 < 12m || fMod100 > 14m))
        {
            return "few";
        }

        return "other";
    }

    private static string SelectBelarusian(in PluralOperands operands)
    {
        var mod10 = operands.N % 10m;
        var mod100 = operands.N % 100m;
        if (IsInteger(mod10) && mod10 == 1m && !(IsInteger(mod100) && mod100 == 11m))
        {
            return "one";
        }

        if (IsIntegerInRange(mod10, 2m, 4m) && !IsIntegerInRange(mod100, 12m, 14m))
        {
            return "few";
        }

        if ((IsInteger(mod10) && (mod10 == 0m || (mod10 is >= 5m and <= 9m)))
            || IsIntegerInRange(mod100, 11m, 14m))
        {
            return "many";
        }

        return "other";
    }

    private static string SelectPolish(in PluralOperands operands)
    {
        if (operands.V != 0)
        {
            return "other";
        }

        var mod10 = operands.I % 10m;
        var mod100 = operands.I % 100m;
        if (operands.I == 1m)
        {
            return "one";
        }

        if (mod10 is >= 2m and <= 4m && (mod100 < 12m || mod100 > 14m))
        {
            return "few";
        }

        if (((mod10 is 0m or 1m) && operands.I != 1m)
            || (mod10 is >= 5m and <= 9m)
            || (mod100 is >= 12m and <= 14m))
        {
            return "many";
        }

        return "other";
    }

    private static string SelectCzechSlovak(in PluralOperands operands)
    {
        if (operands.V != 0)
        {
            return "many";
        }

        if (operands.I == 1m)
        {
            return "one";
        }

        if (operands.I is >= 2m and <= 4m)
        {
            return "few";
        }

        return "other";
    }

    private static string SelectArabic(in PluralOperands operands)
    {
        if (operands.N == 0m)
        {
            return "zero";
        }

        if (operands.N == 1m)
        {
            return "one";
        }

        if (operands.N == 2m)
        {
            return "two";
        }

        var mod100 = operands.N % 100m;
        if (IsIntegerInRange(mod100, 3m, 10m))
        {
            return "few";
        }

        return IsIntegerInRange(mod100, 11m, 99m) ? "many" : "other";
    }

    private static string SelectSlovenian(in PluralOperands operands)
    {
        if (operands.V != 0)
        {
            return "few";
        }

        var mod100 = operands.I % 100m;
        if (mod100 == 1m)
        {
            return "one";
        }

        if (mod100 == 2m)
        {
            return "two";
        }

        return mod100 is 3m or 4m ? "few" : "other";
    }

    private static bool IsInteger(decimal value) => value == decimal.Truncate(value);

    private static bool IsIntegerInRange(decimal value, decimal minimum, decimal maximum) =>
        IsInteger(value) && value >= minimum && value <= maximum;

    private static string GetLanguage(string? localeTag)
    {
        if (string.IsNullOrEmpty(localeTag))
        {
            return string.Empty;
        }

        var separator = localeTag.IndexOf('-');
        var language = separator < 0 ? localeTag : localeTag[..separator];
        return language.ToLowerInvariant();
    }

    private static bool IsPortugalPortuguese(string? localeTag)
    {
        if (string.IsNullOrEmpty(localeTag))
        {
            return false;
        }

        var start = localeTag.IndexOf('-');
        while (start >= 0 && start + 1 < localeTag.Length)
        {
            start++;
            var end = localeTag.IndexOf('-', start);
            if (end < 0)
            {
                end = localeTag.Length;
            }

            if (end - start == 2
                && (localeTag[start] is 'P' or 'p')
                && (localeTag[start + 1] is 'T' or 't'))
            {
                return true;
            }

            start = end < localeTag.Length ? end : -1;
        }

        return false;
    }

    private readonly struct PluralOperands
    {
        internal PluralOperands(decimal number)
        {
            N = number < 0 ? -number : number;
            I = decimal.Truncate(N);
            V = GetScale(N);
            if (V == 0)
            {
                F = 0m;
                return;
            }

            var scale = 1m;
            for (var index = 0; index < V; index++)
            {
                scale *= 10m;
            }

            F = (N - I) * scale;
        }

        internal decimal N { get; }

        internal decimal I { get; }

        internal int V { get; }

        internal decimal F { get; }

        private static int GetScale(decimal value)
        {
            Span<int> bits = stackalloc int[4];
            decimal.GetBits(value, bits);
            return (bits[3] >> 16) & 0xFF;
        }
    }
}
