using Re.Product.Api;

namespace Re.Product;

/// <summary>Complete installed-module observation for one composed host generation. The typed API
/// paginates this observation before it crosses a transport boundary.</summary>
public sealed record ModuleCatalogObservation(
    IReadOnlyList<ModuleInfo> Modules,
    string TrustMode,
    string Root,
    IReadOnlyList<string> BundledRoots,
    ModuleAuditSummary Audit,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> DuplicateIds,
    bool HealthAvailable,
    DateTimeOffset ObservedAt);

/// <summary>Complete verified registry-offer observation for one host generation. The typed API
/// paginates the offers before it crosses a transport boundary.</summary>
public sealed record ModuleRegistryObservation(
    string Source,
    string Name,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    bool Stale,
    string? Warning,
    IReadOnlyList<ModuleOffer> Modules,
    IReadOnlyList<ModuleRegistrySourceInfo> Sources,
    int HiddenForPlatform);

/// <summary>Read-only source of installed module inventory, trust audit and signed registry
/// offers for one composed host generation. Implementations observe manifest/catalog data and
/// process health without loading or executing isolated module code for a query. A missing source
/// fails closed at the typed API with <c>api.capability-unavailable</c>.</summary>
public interface IModuleCatalogSource
{
    /// <summary>Reads the installed module inventory observed for the generation and optionally
    /// its process-local health. Cancellation must be honored and propagated.</summary>
    Task<ModuleCatalogObservation> ReadModulesAsync(
        bool includeHealth, CancellationToken ct = default);

    /// <summary>Reads and verifies the signed registry offers and compares them with the local
    /// installed modules. Never installs, replaces or executes a module. Cancellation must
    /// interrupt a network refresh and propagate instead of returning a cached document.</summary>
    Task<ModuleRegistryObservation> ReadRegistryAsync(
        bool refresh, CancellationToken ct = default);
}
