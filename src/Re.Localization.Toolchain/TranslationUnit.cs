using System.Collections.ObjectModel;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>One translatable message unit extracted from a canonical source catalog. The unit
/// preserves the source catalog locale and content hash, the raw template text, the parsed
/// ordered message parts (placeholders, formatting, select and plural branches) and the
/// per-argument requirement summary.</summary>
/// <param name="Key">The dotted message key.</param>
/// <param name="SourceLocale">The normalized source catalog locale.</param>
/// <param name="SourceHash">The source catalog content hash the unit belongs to.</param>
/// <param name="SourceText">The raw ICU template text from the source catalog.</param>
/// <param name="Parts">The segmented message structure.</param>
/// <param name="Arguments">Per-argument structural requirements ordered by name.</param>
public sealed record TranslationUnit(
    string Key,
    string SourceLocale,
    string SourceHash,
    string SourceText,
    IReadOnlyList<MessagePart> Parts,
    IReadOnlyList<ArgumentRequirement> Arguments);

/// <summary>Structured extraction of a canonical source catalog for offline translation.</summary>
/// <param name="SourceLocale">The normalized source catalog locale.</param>
/// <param name="SourceHash">The source catalog content hash.</param>
/// <param name="SourceProvenance">The source catalog's optional provenance envelope.</param>
/// <param name="Units">Translation units ordered by key ordinal.</param>
public sealed record TranslationUnitSet(
    string SourceLocale,
    string SourceHash,
    TranslationProvenance? SourceProvenance,
    IReadOnlyList<TranslationUnit> Units);

/// <summary>Extracts structured translation units from a validated canonical source catalog.</summary>
public static class TranslationUnitExtractor
{
    /// <summary>Validates the source catalog and segments every message into a deterministic,
    /// key-ordered translation unit set. Non-source catalogs, malformed messages and limit
    /// violations fail closed with diagnostics and no units.</summary>
    public static ToolchainResult<TranslationUnitSet> Extract(
        LocalizationCatalog sourceCatalog,
        ToolchainLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(sourceCatalog);
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);

        ToolchainValidator.ValidateSourceCatalogCore(sourceCatalog, effective, diagnostics);
        if (diagnostics.HasDiagnostics)
        {
            return ToolchainResult<TranslationUnitSet>.Failure(diagnostics.ToList());
        }

        var units = new List<TranslationUnit>(sourceCatalog.Messages.Count);
        foreach (var key in sourceCatalog.Messages.Keys.Order(StringComparer.Ordinal))
        {
            var sourceText = sourceCatalog.Messages[key];
            var layout = MessageSegmenter.Segment(sourceText, effective);
            if (!layout.IsSuccess)
            {
                diagnostics.AddRange(layout.Diagnostics);
                continue;
            }

            units.Add(new TranslationUnit(
                key,
                sourceCatalog.Locale,
                sourceCatalog.ContentHash,
                sourceText,
                layout.Value!.Parts,
                layout.Value.Arguments));
        }

        if (diagnostics.HasDiagnostics)
        {
            return ToolchainResult<TranslationUnitSet>.Failure(diagnostics.ToList());
        }

        return ToolchainResult<TranslationUnitSet>.Success(
            new TranslationUnitSet(
                sourceCatalog.Locale,
                sourceCatalog.ContentHash,
                sourceCatalog.Provenance,
                new ReadOnlyCollection<TranslationUnit>(units)));
    }
}
