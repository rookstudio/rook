using System.Collections.ObjectModel;

namespace Re.Localization.Toolchain;

/// <summary>One offline glossary mapping from a source term to its preferred target-language
/// equivalent, with an optional note.</summary>
/// <param name="Source">The source-language term.</param>
/// <param name="Target">The preferred target-language term.</param>
/// <param name="Note">Optional usage note.</param>
public sealed record GlossaryTerm(string Source, string Target, string? Note = null);

/// <summary>Locale-specific or general glossary supplied to an offline translation provider.</summary>
/// <param name="Terms">The glossary terms.</param>
public sealed record TranslationGlossary(IReadOnlyList<GlossaryTerm> Terms);

/// <summary>Context metadata supplied to an offline translation provider. All fields are plain
/// text; they are data for the provider and never executable templates.</summary>
/// <param name="ModuleId">Optional module identifier the strings belong to.</param>
/// <param name="Surface">Optional UI surface or screen name.</param>
/// <param name="Tone">Optional tone or style guidance.</param>
/// <param name="Description">Optional longer context description.</param>
/// <param name="Notes">Optional list of additional context notes.</param>
public sealed record TranslationContext(
    string? ModuleId = null,
    string? Surface = null,
    string? Tone = null,
    string? Description = null,
    IReadOnlyList<string>? Notes = null);

/// <summary>Input passed to an offline translation provider for one target locale.</summary>
/// <param name="TargetLocale">The normalized target locale.</param>
/// <param name="SourceLocale">The normalized source locale.</param>
/// <param name="SourceHash">The source catalog content hash.</param>
/// <param name="Units">The translation units ordered by key.</param>
/// <param name="Glossary">Optional validated glossary.</param>
/// <param name="Context">Optional validated context.</param>
/// <param name="Limits">The effective toolchain limits.</param>
public sealed record TranslationRequest(
    string TargetLocale,
    string SourceLocale,
    string SourceHash,
    IReadOnlyList<TranslationUnit> Units,
    TranslationGlossary? Glossary = null,
    TranslationContext? Context = null,
    ToolchainLimits? Limits = null);

/// <summary>Result of an offline translation provider call. A provider reports failures through
/// diagnostics instead of producing a partial translation map.</summary>
/// <param name="Translations">Translated ICU templates keyed by message key.</param>
/// <param name="Diagnostics">Provider findings; when non-empty the pipeline rejects the batch.</param>
public sealed record TranslationProviderResult(
    IReadOnlyDictionary<string, string> Translations,
    IReadOnlyList<ToolchainDiagnostic> Diagnostics)
{
    /// <summary>True when no provider diagnostics were reported.</summary>
    public bool IsSuccess => Diagnostics.Count == 0;

    /// <summary>Creates a successful result with an immutable copy of the translations.</summary>
    public static TranslationProviderResult Success(IReadOnlyDictionary<string, string> translations)
    {
        ArgumentNullException.ThrowIfNull(translations);
        var copy = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in translations)
        {
            copy[pair.Key] = pair.Value;
        }

        return new TranslationProviderResult(
            new ReadOnlyDictionary<string, string>(copy),
            []);
    }

    /// <summary>Creates a failed result with no translations.</summary>
    public static TranslationProviderResult Failure(IReadOnlyList<ToolchainDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        return new TranslationProviderResult(
            new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)),
            diagnostics);
    }
}

/// <summary>Offline translation provider abstraction. Implementations run entirely in-process
/// with no network dependency; they receive structured units plus glossary/context and return
/// candidate ICU templates that the toolchain validates before an overlay can exist.</summary>
public interface ITranslationProvider
{
    /// <summary>The provider identifier recorded in machine provenance.</summary>
    string Provider { get; }

    /// <summary>The model identifier recorded in machine provenance.</summary>
    string Model { get; }

    /// <summary>The pipeline or model version recorded in machine provenance.</summary>
    string Version { get; }

    /// <summary>True when the provider is a deterministic test double whose output must never
    /// be marked reviewed or published as a normal overlay. Test-only output stays
    /// <see cref="TranslationProvenanceKind.MachineProvisional"/> and carries the reserved
    /// <c>test-only:</c> provenance provider marker handled by the toolchain validators.</summary>
    bool IsTestOnly => false;

    /// <summary>Translates the requested units for one target locale.</summary>
    TranslationProviderResult Translate(
        TranslationRequest request,
        CancellationToken cancellationToken = default);
}
