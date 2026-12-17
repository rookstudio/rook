using System.Diagnostics.CodeAnalysis;

namespace Re.Localization;

/// <summary>Validates and normalizes the BCP-47-like locale subset used by catalogs and the
/// resolver: <c>language</c>, optional script, optional region and optional variants, separated
/// by <c>-</c> (an input <c>_</c> separator is normalized to <c>-</c>).</summary>
public static class LocalizationLocale
{
    /// <summary>The default source locale when a catalog does not name one.</summary>
    public const string DefaultSourceLocale = "en";

    private const int MaxTagLength = 64;
    private const int MaxVariants = 4;

    /// <summary>Tries to validate and normalize a locale tag. Language is lowercased, script
    /// titlecased, region uppercased and variants lowercased; <c>_</c> separators become
    /// <c>-</c>.</summary>
    public static bool TryNormalize(string? tag, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrEmpty(tag) || tag.Length > MaxTagLength)
        {
            return false;
        }

        foreach (var character in tag)
        {
            if (character is '_' or '-')
            {
                continue;
            }

            if (!char.IsAsciiLetterOrDigit(character))
            {
                return false;
            }
        }

        var segments = tag.Split(['-', '_'], StringSplitOptions.None);
        if (segments.Length is < 1 or > 8)
        {
            return false;
        }

        var primary = segments[0];
        if (!IsAsciiLetters(primary, 2, 3))
        {
            return false;
        }

        var builder = new System.Text.StringBuilder(MaxTagLength);
        builder.Append(primary.ToLowerInvariant());

        var index = 1;
        if (index < segments.Length && IsAsciiLetters(segments[index], 4, 4))
        {
            var script = segments[index++];
            builder.Append('-')
                .Append(char.ToUpperInvariant(script[0]))
                .Append(script[1..].ToLowerInvariant());
        }

        if (index < segments.Length && IsRegion(segments[index]))
        {
            builder.Append('-').Append(segments[index++].ToUpperInvariant());
        }

        if (index < segments.Length && segments.Length - index > MaxVariants)
        {
            return false;
        }

        var variants = new HashSet<string>(StringComparer.Ordinal);
        for (; index < segments.Length; index++)
        {
            var variant = segments[index];
            if (!IsVariant(variant))
            {
                return false;
            }

            var normalizedVariant = variant.ToLowerInvariant();
            if (!variants.Add(normalizedVariant))
            {
                return false;
            }

            builder.Append('-').Append(normalizedVariant);
        }

        normalized = builder.ToString();
        return true;
    }

    /// <summary>True when <paramref name="tag"/> is a valid supported locale tag.</summary>
    public static bool IsValid(string? tag) => TryNormalize(tag, out _);

    /// <summary>Normalizes a locale tag or throws <see cref="ArgumentException"/> when it is not
    /// valid.</summary>
    /// <exception cref="ArgumentException"><paramref name="tag"/> is not a valid locale tag.</exception>
    public static string Normalize(string tag)
    {
        if (!TryNormalize(tag, out var normalized))
        {
            throw new ArgumentException($"'{tag}' is not a valid locale tag.", nameof(tag));
        }

        return normalized;
    }

    internal static string GetLanguage(string normalizedTag)
    {
        var separator = normalizedTag.IndexOf('-');
        return separator < 0 ? normalizedTag : normalizedTag[..separator];
    }

    internal static IEnumerable<string> GetFallbackChain(string normalizedTag)
    {
        var separatorIndex = normalizedTag.Length;
        while (separatorIndex > 0)
        {
            yield return normalizedTag[..separatorIndex];
            separatorIndex = normalizedTag.LastIndexOf('-', separatorIndex - 1);
        }
    }

    private static bool IsAsciiLetters(string value, int minLength, int maxLength)
    {
        if (value.Length < minLength || value.Length > maxLength)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsAsciiLetter(character))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsRegion(string value)
    {
        if (value.Length == 2)
        {
            return char.IsAsciiLetter(value[0]) && char.IsAsciiLetter(value[1]);
        }

        if (value.Length == 3)
        {
            return char.IsAsciiDigit(value[0]) && char.IsAsciiDigit(value[1]) && char.IsAsciiDigit(value[2]);
        }

        return false;
    }

    private static bool IsVariant(string value)
    {
        if (value.Length is < 4 or > 8)
        {
            return false;
        }

        if (char.IsAsciiDigit(value[0]))
        {
            if (value.Length != 4)
            {
                return false;
            }

            for (var index = 1; index < value.Length; index++)
            {
                if (!char.IsAsciiDigit(value[index]))
                {
                    return false;
                }
            }

            return true;
        }

        if (value.Length < 5)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
