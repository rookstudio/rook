using Re.Module.Sdk;

namespace Re.Product.Api;

/// <summary>Query for the installed module inventory.</summary>
/// <param name="IncludeHealth">When true, includes the process-local module load and plugin
/// activation health observed by the host; when false the inventory is manifest/audit only.</param>
/// <param name="Page">Opaque bounded paging request. A cursor is bound to this query, the current
/// catalog generation, state revision and daemon epoch, so a mutation invalidates it with
/// <c>query.stale-cursor</c>.</param>
public sealed record ModulesQuery(
    bool IncludeHealth = true,
    PageRequest? Page = null);

/// <summary>Process-local load and plugin activation health observed for one installed module.
/// It is an observation only and never executes module code.</summary>
public sealed record ModuleHealthState(
    string ModuleId,
    string State,
    IReadOnlyList<string> Errors,
    IReadOnlyDictionary<string, string> Plugins);

/// <summary>One installed module as the typed application API reads it: manifest identity,
/// trust evidence, declared contributions and optional observed health. It carries no live
/// provider, plugin host or load context reference.</summary>
public sealed record ModuleInfo(
    string Id,
    string Version,
    string Kind,
    string Distribution,
    string Execution,
    string Origin,
    string Root,
    string Directory,
    string Entry,
    string Assembly,
    bool Signed,
    string Verification,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Settings,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<ModuleGameContribution> Games,
    ModuleHealthState? Health = null);

/// <summary>Trust and catalog audit observation captured when the installed module inventory was
/// projected. It is evidence, never a permission grant.</summary>
public sealed record ModuleAuditSummary(
    bool Healthy,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Notes,
    string Revocation,
    string TrustStore,
    string TrustStorePath,
    int TrustRecords);

/// <summary>One bounded page of installed modules together with the catalog audit and health
/// metadata observed for that generation. <see cref="DuplicateIds"/> names module ids present in
/// more than one load root so lookups refuse them instead of silently picking one root.</summary>
public sealed record ModulesPage(
    IReadOnlyList<ModuleInfo> Items,
    string? NextCursor,
    string Generation,
    long StateRevision,
    string DaemonEpoch,
    string TrustMode,
    string Root,
    IReadOnlyList<string> BundledRoots,
    ModuleAuditSummary Audit,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> DuplicateIds,
    bool HealthAvailable,
    DateTimeOffset ObservedAt);

/// <summary>One installed module's detail together with the catalog audit observation.</summary>
public sealed record ModuleDetail(
    ModuleInfo Module,
    string TrustMode,
    ModuleAuditSummary Audit,
    IReadOnlyList<string> Warnings,
    bool HealthAvailable,
    string CatalogGeneration,
    long StateRevision)
{
    /// <summary>The daemon boot epoch this detail was read from.</summary>
    public string DaemonEpoch { get; init; } = string.Empty;
}

/// <summary>Query for the signed module registry offers.</summary>
/// <param name="Refresh">When true, ignores a fresh cached registry document and fetches the
/// configured source; when false a fresh cache may answer without network access.</param>
/// <param name="Page">Opaque bounded paging request. A cursor is bound to this query, the current
/// catalog generation, state revision and daemon epoch, so a mutation invalidates it with
/// <c>query.stale-cursor</c>.</param>
public sealed record ModuleRegistryQuery(
    bool Refresh = false,
    PageRequest? Page = null);

/// <summary>One dependency range declared by a registry offer.</summary>
public sealed record ModuleOfferDependency(string Id, string Range);

/// <summary>One module offered by the verified signed registry, compared with the installed set.
/// <see cref="UpdateAvailable"/> is true only when the module is installed and the offered version
/// is newer than the installed version.</summary>
public sealed record ModuleOffer(
    string Id,
    string Version,
    string Kind,
    string DisplayName,
    string Summary,
    bool Optional,
    bool Default,
    string? Group,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Platforms,
    IReadOnlyList<ModuleOfferDependency> Dependencies,
    string PackageUrl,
    string Sha256,
    string? License,
    string? Homepage,
    string? Source,
    bool Installed,
    string? InstalledVersion,
    bool UpdateAvailable)
{
    /// <summary>Optional advisory discovery triggers declared by the signed registry offer.
    /// Missing or null JSON normalizes to an empty list; triggers never authorize execution.</summary>
    public IReadOnlyList<string> Triggers
    {
        get => _triggers;
        init => _triggers = value ?? [];
    }

    private readonly IReadOnlyList<string> _triggers = [];
}

/// <summary>One child registry behind the signed root index.</summary>
public sealed record ModuleRegistrySourceInfo(
    string Name,
    string Source,
    bool Stale,
    string? Warning);

/// <summary>One bounded page of verified registry offers for the current host platform together
/// with the registry identity and install/update comparison. Reads never install or replace a
/// module.</summary>
public sealed record ModuleRegistryPage(
    IReadOnlyList<ModuleOffer> Items,
    string? NextCursor,
    string Generation,
    long StateRevision,
    string DaemonEpoch,
    string Source,
    string Name,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    bool Stale,
    string? Warning,
    IReadOnlyList<ModuleRegistrySourceInfo> Sources,
    int HiddenForPlatform);

/// <summary>Stable domain refusal codes for read-only module queries. They keep their own
/// identity instead of collapsing into generic API errors.</summary>
public static class ModuleErrorCodes
{
    /// <summary>No installed module owns the requested id.</summary>
    public const string NotFound = "module.not-found";

    /// <summary>More than one installed root supplies the requested module id.</summary>
    public const string DuplicateId = "module.duplicate-id";

    /// <summary>No valid module inventory observation exists for the current catalog.</summary>
    public const string CatalogUnavailable = "module.catalog-unavailable";

    /// <summary>The signed module registry could not be loaded or verified.</summary>
    public const string RegistryUnavailable = "module.registry-unavailable";
}

/// <summary>Read-only installed module, audit and registry queries added in application API minor
/// 1. Implementations without module support inherit the fail-closed default methods so additive
/// interface growth never invents data.</summary>
public interface IModulesApi
{
    /// <summary>Reads one bounded page of the installed module inventory, trust audit and
    /// optionally live process health without loading or executing module code. The host stamps
    /// the current catalog generation, state revision and daemon epoch.</summary>
    Task<ModulesPage> QueryModulesAsync(
        ModulesQuery? query = null, CancellationToken ct = default) =>
        throw Unavailable();

    /// <summary>Reads one installed module's detail and the catalog audit observation. Refuses
    /// with <see cref="ModuleErrorCodes.NotFound"/> when the id is not installed and
    /// <see cref="ModuleErrorCodes.DuplicateId"/> when multiple roots supply it.</summary>
    Task<ModuleDetail> GetModuleAsync(
        string moduleId, CancellationToken ct = default) =>
        throw Unavailable();

    /// <summary>Reads one bounded page of verified signed module registry offers without
    /// installing anything. A network fetch uses the configured registry source and is governed by
    /// the caller's cancellation token; a missing or invalid registry refuses with
    /// <see cref="ModuleErrorCodes.RegistryUnavailable"/>.</summary>
    Task<ModuleRegistryPage> QueryModuleRegistryAsync(
        ModuleRegistryQuery? query = null, CancellationToken ct = default) =>
        throw Unavailable();

    private static ApiException Unavailable() => new(new ApiError(
        ApiErrorCodes.CapabilityUnavailable,
        "This application API implementation does not provide read-only module queries.",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["capability"] = "modules",
        }));
}
