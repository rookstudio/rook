namespace Re.Localization;

/// <summary>Stable categories of diagnostics returned by catalog parsing, validation and
/// rendering. No API path uses exceptions for malformed data, missing keys or missing
/// arguments.</summary>
public enum LocalizationDiagnosticCode
{
    /// <summary>The document is not syntactically valid JSON or has the wrong JSON value kind.</summary>
    InvalidJson,

    /// <summary>The catalog document exceeds the configured byte limit.</summary>
    JsonTooLarge,

    /// <summary>A JSON object contains a property outside the format version 1 schema.</summary>
    UnknownField,

    /// <summary>A required JSON property is absent.</summary>
    MissingField,

    /// <summary>The <c>format</c> value is absent or is not exactly <c>1</c>.</summary>
    UnsupportedFormat,

    /// <summary>A JSON object contains the same property name twice.</summary>
    DuplicateJsonKey,

    /// <summary>A locale tag is not in the supported BCP-47-like subset.</summary>
    InvalidLocale,

    /// <summary>The catalog exceeds the configured message count limit.</summary>
    TooManyMessages,

    /// <summary>A message key is empty, malformed, too long or has too many segments.</summary>
    InvalidKey,

    /// <summary>A message template exceeds the configured length limit.</summary>
    MessageTooLong,

    /// <summary>A message contains a forbidden control character or markup delimiter.</summary>
    InvalidMessage,

    /// <summary>A message template has malformed or unbalanced ICU syntax.</summary>
    MalformedMessage,

    /// <summary>A plural/selectordinal/select expression nests deeper than the configured limit.</summary>
    NestingTooDeep,

    /// <summary>A message contains more argument expressions than the configured limit.</summary>
    TooManyArguments,

    /// <summary>A plural/selectordinal/select expression has more branches than the configured limit.</summary>
    TooManyBranches,

    /// <summary>An ICU argument name is empty, too long or outside the identifier subset.</summary>
    InvalidArgumentName,

    /// <summary>An argument uses an ICU type outside the bounded subset (<c>plural</c>,
    /// <c>selectordinal</c>, <c>select</c>, <c>number</c>, <c>date</c>, <c>time</c> and
    /// <c>list</c>).</summary>
    UnsupportedArgumentType,

    /// <summary>A plural or selectordinal branch selector is not a supported keyword or
    /// <c>=N</c> form.</summary>
    InvalidPluralOption,

    /// <summary>A select branch selector is not a valid option name.</summary>
    InvalidSelectOption,

    /// <summary>A plural, selectordinal or select expression does not define the required
    /// <c>other</c> branch.</summary>
    MissingOtherBranch,

    /// <summary>A plural, selectordinal or select expression defines the same branch selector
    /// twice.</summary>
    DuplicateBranch,

    /// <summary>Provenance metadata is malformed or lacks fields required by its kind.</summary>
    InvalidProvenance,

    /// <summary>A non-source catalog has no provenance envelope.</summary>
    MissingProvenance,

    /// <summary>A source hash string is not in canonical <c>sha256:&lt;64 lowercase hex&gt;</c> form.</summary>
    InvalidSourceHash,

    /// <summary>A non-source catalog does not declare which source catalog hash it translates.</summary>
    MissingSourceHash,

    /// <summary>A catalog declares a source hash that does not match the source catalog content.</summary>
    SourceHashMismatch,

    /// <summary>A catalog's locale/sourceLocale relation is inconsistent with the source catalog.</summary>
    SourceLocaleMismatch,

    /// <summary>Translation keys are missing or unknown relative to the source catalog.</summary>
    KeySetMismatch,

    /// <summary>Translation and source messages do not use the same argument names.</summary>
    ArgumentMismatch,

    /// <summary>An argument is a placeholder in one message and plural/select in the other.</summary>
    ArgumentKindMismatch,

    /// <summary>Select branches do not define the same option set as the source.</summary>
    SelectOptionMismatch,

    /// <summary>Plural or selectordinal explicit <c>=N</c> branches do not match the source.</summary>
    PluralOptionMismatch,

    /// <summary>A requested message key is absent from every candidate catalog.</summary>
    MissingKey,

    /// <summary>A message argument required for rendering was not supplied or is null.</summary>
    MissingArgument,

    /// <summary>A supplied argument has a value type the argument expression cannot use.</summary>
    ArgumentTypeMismatch,

    /// <summary>A key resolved through a fallback locale instead of the requested locale.</summary>
    FallbackUsed,

    /// <summary>A formatting style is outside the supported named-style whitelist for its argument
    /// type; patterns, skeletons, code and markup are never accepted.</summary>
    UnsupportedArgumentStyle,

    /// <summary>A translation uses a different formatting style than the source for the same
    /// argument.</summary>
    ArgumentStyleMismatch,

    /// <summary>A locale has no bundled CLDR data for the requested plural, ordinal or list
    /// operation; a safe fallback was used instead.</summary>
    UnsupportedLocale,

    /// <summary>A list formatting argument produced more items than the configured limit.</summary>
    TooManyListItems,
}

/// <summary>One structured, non-throwing finding from parsing, validation or rendering.</summary>
/// <param name="Code">The stable diagnostic category.</param>
/// <param name="Message">A human-readable explanation suitable for logs and developer tools.</param>
/// <param name="Key">The message key involved, when the finding is key-specific.</param>
/// <param name="Argument">The ICU argument name involved, when the finding is argument-specific.</param>
/// <param name="Locale">The locale tag involved, when the finding is locale-specific.</param>
public sealed record LocalizationDiagnostic(
    LocalizationDiagnosticCode Code,
    string Message,
    string? Key = null,
    string? Argument = null,
    string? Locale = null);
