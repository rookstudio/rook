namespace Re.Localization.Toolchain;

/// <summary>Bounds applied by the authoring toolchain. <see cref="Localization"/> is forwarded to
/// Re.Localization catalog parsing, validation and formatting; the remaining bounds cap
/// diagnostics, glossary and context metadata used by the offline translation pipeline.</summary>
public sealed record ToolchainLimits
{
    /// <summary>The shared default limits.</summary>
    public static ToolchainLimits Default { get; } = new();

    /// <summary>Catalog format bounds from Re.Localization.</summary>
    public LocalizationLimits Localization { get; init; } = LocalizationLimits.Default;

    /// <summary>Maximum number of diagnostics retained by one operation.</summary>
    public int MaxDiagnostics { get; init; } = 256;

    /// <summary>Maximum number of glossary terms accepted by a translation request.</summary>
    public int MaxGlossaryTerms { get; init; } = 512;

    /// <summary>Maximum character length of one glossary term field.</summary>
    public int MaxGlossaryTermLength { get; init; } = 256;

    /// <summary>Maximum total character length of all context fields and notes.</summary>
    public int MaxContextLength { get; init; } = 2048;

    /// <summary>Maximum number of context notes accepted by a translation request.</summary>
    public int MaxContextNotes { get; init; } = 32;

    /// <summary>Maximum number of distinct locales processed by a coverage check.</summary>
    public int MaxLocales { get; init; } = 256;

    internal LocalizationLimits EffectiveLocalization => Localization ?? LocalizationLimits.Default;

    internal int EffectiveMaxDiagnostics => Math.Max(1, MaxDiagnostics);

    internal int EffectiveMaxGlossaryTerms => Math.Max(0, MaxGlossaryTerms);

    internal int EffectiveMaxGlossaryTermLength => Math.Max(1, MaxGlossaryTermLength);

    internal int EffectiveMaxContextLength => Math.Max(0, MaxContextLength);

    internal int EffectiveMaxContextNotes => Math.Max(0, MaxContextNotes);

    internal int EffectiveMaxLocales => Math.Max(1, MaxLocales);
}
