namespace Re.Localization;

/// <summary>Upper bounds applied while parsing, storing, validating and formatting localization
/// data. The defaults are sized for UI catalogs; callers can lower any bound for a specific
/// surface without changing the format.</summary>
public sealed record LocalizationLimits
{
    /// <summary>The shared default limits.</summary>
    public static LocalizationLimits Default { get; } = new();

    /// <summary>Maximum UTF-8 byte size of one catalog document.</summary>
    public int MaxJsonBytes { get; init; } = 4 * 1024 * 1024;

    /// <summary>Maximum number of messages in a catalog.</summary>
    public int MaxMessages { get; init; } = 10_000;

    /// <summary>Maximum length of one dotted message key, in characters.</summary>
    public int MaxKeyLength { get; init; } = 256;

    /// <summary>Maximum number of dot-separated segments in a message key.</summary>
    public int MaxKeySegments { get; init; } = 16;

    /// <summary>Maximum length of one key segment, in characters.</summary>
    public int MaxSegmentLength { get; init; } = 64;

    /// <summary>Maximum length of one ICU message template, in characters.</summary>
    public int MaxMessageLength { get; init; } = 8_192;

    /// <summary>Maximum length of a provenance metadata field, in characters.</summary>
    public int MaxProvenanceFieldLength { get; init; } = 128;

    /// <summary>Maximum length of an ICU argument name, in characters.</summary>
    public int MaxArgumentNameLength { get; init; } = 64;

    /// <summary>Maximum number of argument expressions in one message template.</summary>
    public int MaxArgumentsPerMessage { get; init; } = 32;

    /// <summary>Maximum number of branches in one plural or select argument.</summary>
    public int MaxBranchesPerArgument { get; init; } = 32;

    /// <summary>Maximum nesting depth of plural/select/selectordinal branches.</summary>
    public int MaxNestingDepth { get; init; } = 8;

    /// <summary>Maximum number of items enumerated from a list formatting argument. Longer
    /// sequences are truncated to this many leading items and reported.</summary>
    public int MaxListItems { get; init; } = 64;
}
