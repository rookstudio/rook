using System.Globalization;

namespace Re.Localization;

/// <summary>Parses and renders the bounded ICU MessageFormat subset: named placeholders
/// <c>{arg}</c>, <c>plural</c> and <c>select</c> arguments, escaped braces and apostrophes, and
/// <c>#</c> plural counts. Malformed templates and missing arguments return structured
/// diagnostics instead of throwing; supplied argument values are treated as literal text and are
/// never re-parsed as templates.</summary>
/// <remarks>Plural categories follow CLDR cardinal rules for Arabic (<c>ar</c>), Belarusian
/// (<c>be</c>), Bengali (<c>bn</c>), Bosnian (<c>bs</c>), Bulgarian (<c>bg</c>), Catalan
/// (<c>ca</c>), Czech (<c>cs</c>), Dutch (<c>nl</c>), English (<c>en</c>), Estonian (<c>et</c>),
/// Finnish (<c>fi</c>), French (<c>fr</c>), Galician (<c>gl</c>), German (<c>de</c>), Greek
/// (<c>el</c>), Hindi (<c>hi</c>), Hungarian (<c>hu</c>), Italian (<c>it</c>), Japanese
/// (<c>ja</c>), Korean (<c>ko</c>), Lao (<c>lo</c>), Malay (<c>ms</c>), Norwegian (<c>nb</c>,
/// <c>no</c>), Polish (<c>pl</c>), Portuguese (<c>pt</c> and the regional <c>pt-PT</c> rule),
/// Russian (<c>ru</c>), Serbian/Croatian (<c>sr</c>, <c>hr</c>), Slovak (<c>sk</c>), Slovenian
/// (<c>sl</c>), Spanish (<c>es</c>), Swedish (<c>sv</c>), Thai (<c>th</c>), Ukrainian
/// (<c>uk</c>), Vietnamese (<c>vi</c>), Chinese (<c>zh</c>) and the other-only languages
/// <c>id</c>, <c>ig</c>, <c>ii</c>, <c>km</c>, <c>my</c>, <c>wo</c> and <c>yo</c>. Any other or
/// undetermined locale always selects the <c>other</c> category instead of silently applying
/// English rules.</remarks>
public static class MessageFormatter
{
    /// <summary>Validates a message template without rendering it.</summary>
    public static LocalizationValidationResult Validate(string template, LocalizationLimits? limits = null)
    {
        var diagnostics = new List<LocalizationDiagnostic>();
        MessageParser.TryParse(
            template,
            limits ?? LocalizationLimits.Default,
            key: null,
            diagnostics,
            out _);
        return diagnostics.Count == 0 ? LocalizationValidationResult.Success : new LocalizationValidationResult(diagnostics);
    }

    /// <summary>Renders a message template with the supplied arguments and culture. Missing or
    /// mistyped arguments produce diagnostics and best-effort text. A malformed template returns
    /// <c>null</c> text with parse diagnostics. Plural category selection uses the culture's
    /// language with the CLDR rules described on <see cref="MessageFormatter"/>; unsupported
    /// languages fall back to <c>other</c>.</summary>
    public static MessageFormatResult Render(
        string template,
        IReadOnlyDictionary<string, object?>? arguments,
        CultureInfo culture,
        LocalizationLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return MessageRenderer.Render(
            template,
            arguments,
            culture,
            limits ?? LocalizationLimits.Default);
    }
}
