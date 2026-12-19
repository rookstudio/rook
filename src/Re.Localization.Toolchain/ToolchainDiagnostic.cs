namespace Re.Localization.Toolchain;

/// <summary>Stable categories of diagnostics emitted by the offline localization authoring
/// toolchain. Core catalog parsing and rendering diagnostics remain in
/// <see cref="LocalizationDiagnosticCode"/> and are preserved on
/// <see cref="ToolchainDiagnostic.SourceCode"/> when the toolchain wraps one.</summary>
public enum ToolchainDiagnosticCode
{
    /// <summary>A catalog document or catalog instance is malformed or violates bounds.</summary>
    InvalidCatalog,

    /// <summary>A translation overlay is structurally invalid or inconsistent with its source.</summary>
    InvalidOverlay,

    /// <summary>A locale tag is malformed or a target locale equals the source locale.</summary>
    InvalidLocale,

    /// <summary>Raw catalog text violates the plain-text or ICU template policy.</summary>
    InvalidMessage,

    /// <summary>A provider translation is malformed or violates the plain-text or ICU policy.</summary>
    MalformedTranslation,

    /// <summary>A source key is absent from an overlay or provider result.</summary>
    MissingKey,

    /// <summary>An overlay or provider result contains a key absent from the source catalog.</summary>
    ExtraKey,

    /// <summary>Translation arguments do not match the source argument names.</summary>
    ArgumentMismatch,

    /// <summary>An argument has a different placeholder, plural, select, ordinal or formatting
    /// kind than the source argument.</summary>
    ArgumentKindMismatch,

    /// <summary>A formatting argument uses a different named style than the source.</summary>
    ArgumentStyleMismatch,

    /// <summary>A select expression defines a different option set than the source.</summary>
    SelectOptionMismatch,

    /// <summary>Explicit plural or selectordinal <c>=N</c> branches differ from the source.</summary>
    ExplicitPluralBranchMismatch,

    /// <summary>A plural or selectordinal expression omits a CLDR category required by the target
    /// locale.</summary>
    MissingPluralCategory,

    /// <summary>The bundled CLDR data has no rule for the locale, so required plural categories
    /// cannot be checked.</summary>
    UnsupportedLocale,

    /// <summary>Catalog or overlay source locale metadata is inconsistent.</summary>
    SourceLocaleMismatch,

    /// <summary>A non-source overlay or translation lacks a provenance envelope.</summary>
    MissingProvenance,

    /// <summary>Provenance metadata is malformed or lacks fields required by its kind.</summary>
    InvalidProvenance,

    /// <summary>A non-source overlay or translation does not declare a source catalog hash.</summary>
    MissingSourceHash,

    /// <summary>A source hash is not in canonical <c>sha256:&lt;hex&gt;</c> form.</summary>
    InvalidSourceHash,

    /// <summary>An overlay or override was produced for a different source catalog hash and is
    /// therefore stale.</summary>
    StaleSourceHash,

    /// <summary>A translation glossary is malformed or exceeds configured bounds.</summary>
    InvalidGlossary,

    /// <summary>Translation context is malformed or exceeds configured bounds.</summary>
    InvalidContext,

    /// <summary>An input exceeds a configured size, count or length bound.</summary>
    LimitExceeded,

    /// <summary>An offline translation provider threw or returned a malformed response.</summary>
    ProviderFailure,

    /// <summary>A provider result is missing a translation for a source key.</summary>
    MissingTranslation,

    /// <summary>More than one overlay was supplied for the same locale.</summary>
    DuplicateLocale,

    /// <summary>A required locale has no overlay at all.</summary>
    MissingLocale,

    /// <summary>A human override catalog is malformed, not human-provenanced, or cannot be
    /// merged into a complete valid overlay.</summary>
    InvalidOverride,

    /// <summary>An offline provider response file is malformed or outside the supported
    /// schema.</summary>
    InvalidResponse,

    /// <summary>An offline translation cache file is malformed or outside the supported
    /// schema.</summary>
    InvalidCache,

    /// <summary>Diagnostics exceeded the configured count bound and were truncated.</summary>
    DiagnosticsTruncated,
}

/// <summary>One structured, non-throwing finding from an authoring toolchain operation.</summary>
/// <param name="Code">The stable toolchain diagnostic category.</param>
/// <param name="Message">A bounded explanation suitable for logs and editors.</param>
/// <param name="Key">The message key involved, when key-specific.</param>
/// <param name="Argument">The ICU argument involved, when argument-specific.</param>
/// <param name="Locale">The locale involved, when locale-specific.</param>
/// <param name="SourceCode">The originating <see cref="LocalizationDiagnosticCode"/> when this
/// finding wraps a Re.Localization diagnostic.</param>
public sealed record ToolchainDiagnostic(
    ToolchainDiagnosticCode Code,
    string Message,
    string? Key = null,
    string? Argument = null,
    string? Locale = null,
    LocalizationDiagnosticCode? SourceCode = null);

/// <summary>Result of an operation that produces a value. A failed result carries no value and at
/// least one diagnostic; malformed data never yields a partial value.</summary>
/// <typeparam name="T">The produced reference type.</typeparam>
/// <param name="Value">The produced value, or <c>null</c> when the operation failed.</param>
/// <param name="Diagnostics">All findings collected while performing the operation.</param>
public sealed record ToolchainResult<T>(T? Value, IReadOnlyList<ToolchainDiagnostic> Diagnostics)
    where T : class
{
    /// <summary>True when a value was produced without diagnostics.</summary>
    public bool IsSuccess => Value is not null && Diagnostics.Count == 0;

    internal static ToolchainResult<T> Success(T value) => new(value, []);

    internal static ToolchainResult<T> Failure(IReadOnlyList<ToolchainDiagnostic> diagnostics) => new(null, diagnostics);
}

/// <summary>Result of validating a catalog, message, overlay or toolchain input.</summary>
/// <param name="Diagnostics">All findings; empty when the input is valid.</param>
public sealed record ToolchainValidationResult(IReadOnlyList<ToolchainDiagnostic> Diagnostics)
{
    /// <summary>The shared successful result.</summary>
    public static ToolchainValidationResult Success { get; } = new([]);

    /// <summary>True when no diagnostics were reported.</summary>
    public bool IsValid => Diagnostics.Count == 0;

    internal static ToolchainValidationResult Failure(IReadOnlyList<ToolchainDiagnostic> diagnostics) =>
        new(diagnostics);
}
