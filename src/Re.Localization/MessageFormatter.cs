using System.Globalization;

namespace Re.Localization;

/// <summary>Parses and renders the bounded ICU MessageFormat subset: named placeholders
/// <c>{arg}</c>, <c>plural</c>, <c>selectordinal</c> and <c>select</c> arguments, typed formatting
/// arguments <c>number</c>, <c>date</c>, <c>time</c> and <c>list</c> with a strict whitelist of
/// named styles, escaped braces and apostrophes, and <c>#</c> plural/selectordinal counts.
/// Malformed templates and missing or mistyped arguments return structured diagnostics instead of
/// throwing; supplied argument values are treated as literal text and are never re-parsed as
/// templates.</summary>
/// <remarks>
/// <para>Plural and selectordinal categories follow the official Unicode CLDR 49.0.0 cardinal
/// and ordinal rules for every locale in that release (225 cardinal and 109 ordinal locales),
/// resolved with deterministic parent-tag fallback such as <c>pt-PT</c> to its exact rule,
/// <c>pt-BR</c> to <c>pt</c>, and <c>zh-Hant-TW</c> to a bundled parent. Locales without a
/// bundled rule for the requested kind hide a safe <c>other</c> fallback and report
/// <see cref="LocalizationDiagnosticCode.UnsupportedLocale"/> instead of silently applying
/// English rules. Trailing decimal zeros are visible fraction digits and compact decimal
/// exponents are not represented (<c>c = 0</c>, <c>e = 0</c>).</para>
/// <para>Typed formatting accepts only single named styles: <c>number</c> supports
/// <c>integer</c>, <c>decimal</c> (default) and <c>percent</c> (mapped to BCL N0, N and P);
/// <c>date</c> and <c>time</c> support <c>short</c>, <c>medium</c> (default), <c>long</c> and
/// <c>full</c> (culture patterns from <see cref="DateTimeFormatInfo"/>); <c>list</c> supports
/// <c>conjunction</c> (default) and <c>disjunction</c> (CLDR 49.0.0 list patterns). Patterns,
/// skeletons, code and markup are rejected with
/// <see cref="LocalizationDiagnosticCode.UnsupportedArgumentStyle"/> or
/// <see cref="LocalizationDiagnosticCode.MalformedMessage"/>.</para>
/// <para>Catalog literal policy rejects all bidirectional format controls in source and
/// translation text. Interpolated argument text is never rejected: bidi controls embedded in
/// untrusted string or object text are replaced with U+FFFD, and an argument whose strong
/// direction conflicts with the message base direction (derived from the catalog locale, or the
/// culture for standalone rendering), or which contained a bidi control, is wrapped in one
/// deterministic first-strong isolate pair <c>U+2068 ... U+2069</c>. Trusted BCL-formatted
/// values (numbers, dates, times and simple BCL formattable values) preserve legitimate
/// platform-emitted bidi marks and are only isolated when their strong direction conflicts.
/// Plain text in a matching direction is emitted unchanged.</para>
/// </remarks>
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
    /// <c>null</c> text with parse diagnostics. Plural and selectordinal category selection uses
    /// the culture's language with the vendored CLDR rules described on
    /// <see cref="MessageFormatter"/>; unsupported languages fall back to <c>other</c> with an
    /// <see cref="LocalizationDiagnosticCode.UnsupportedLocale"/> diagnostic. Typed formatting
    /// uses the supplied culture and the strict named-style whitelist; argument text is bidi
    /// protected as described on <see cref="MessageFormatter"/>.</summary>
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
