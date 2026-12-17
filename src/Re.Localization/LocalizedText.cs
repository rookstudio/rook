using System.Globalization;

namespace Re.Localization;

/// <summary>Result of resolving a key through an <see cref="ILocalizationProvider"/>. Missing
/// keys return <see cref="Text"/> = <c>null</c> with a structured diagnostic rather than
/// throwing, so UI surfaces can render a safe fallback.</summary>
/// <param name="Key">The requested message key.</param>
/// <param name="Text">The rendered text; null when the key is missing or the catalog template
/// could not be parsed.</param>
/// <param name="Locale">The locale of the catalog that supplied the text, or the requested locale
/// when no text was found.</param>
/// <param name="IsFallback">True when the text came from a locale other than the first requested
/// preferred locale.</param>
/// <param name="Diagnostics">Structured findings for fallbacks, missing keys or formatting
/// problems.</param>
public sealed record LocalizedText(
    string Key,
    string? Text,
    string Locale,
    bool IsFallback,
    IReadOnlyList<LocalizationDiagnostic> Diagnostics)
{
    /// <summary>True when no message text was found for the key.</summary>
    public bool IsMissing => Text is null;
}

/// <summary>Read-only localization lookup used by UI surfaces.</summary>
public interface ILocalizationProvider
{
    /// <summary>Resolves and renders <paramref name="key"/> using the provider's preferred locale
    /// chain. Placeholders without a supplied argument render best-effort text and report a
    /// <see cref="LocalizationDiagnosticCode.MissingArgument"/> diagnostic. Plural category
    /// selection follows the selected catalog's locale and the CLDR support policy documented on
    /// <see cref="MessageFormatter"/>; when <paramref name="culture"/> is null, formatting also
    /// uses the catalog locale, falling back to invariant formatting for tags unknown to the
    /// platform.</summary>
    LocalizedText Resolve(
        string key,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CultureInfo? culture = null);
}
