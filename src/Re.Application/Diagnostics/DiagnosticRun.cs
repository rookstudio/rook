using Re.Product;

namespace Re.Application.Diagnostics;

/// <summary>Pack provenance and typed continuation metadata for one finding. Legacy compiled game
/// findings carry null keys, actions and pack id.</summary>
internal sealed record DiagnosticFindingMetadata(
    string Code,
    string? TitleKey,
    string? DetailKey,
    DiagnosticRuleNext? Next,
    string? PackId);

/// <summary>Bounded source view with no absolute path, suitable for a later typed API.</summary>
internal sealed record DiagnosticSourceView(
    string Id,
    string Kind,
    string? DisplayName);

internal sealed record DiagnosticRunStats(
    int PacksEvaluated,
    int RulesEvaluated,
    int SourcesRead,
    bool Truncated,
    string RuleCatalogDigest);

/// <summary>The internal result of one diagnostic run: the public report plus the metadata a typed
/// API needs later. On-demand runs never persist anything.</summary>
internal sealed record DiagnosticRun(
    DiagnosticReport Report,
    IReadOnlyList<DiagnosticFindingMetadata> Findings,
    IReadOnlyList<DiagnosticSourceView> Sources,
    DiagnosticRunStats Stats);
