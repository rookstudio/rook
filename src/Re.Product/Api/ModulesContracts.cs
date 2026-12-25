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
    ModuleHealthState? Health = null)
{
    /// <summary>Optional verified view for explicit Desktop review, never an execution grant.</summary>
    public DesktopViewOffer? DesktopView { get; init; }

    /// <summary>Local package controls. Absent for bundled, ambiguous or unmanaged modules.</summary>
    public ModuleMaintenance? Maintenance { get; init; }
}

/// <summary>Installed relationships, independent of registry availability and paging. Disabled
/// dependents still need the package on disk but do not prevent pausing it.</summary>
public sealed record ModuleMaintenance(
    bool Disabled,
    bool Active,
    IReadOnlyList<string> Requires,
    IReadOnlyList<string> RequiredBy,
    IReadOnlyList<string> ActiveDependents,
    IReadOnlyList<string> UnavailableRequirements,
    string? RollbackVersion);

/// <summary>A signed companion entry and the complete set of managed desktop files covered
/// by the review. File names are package-relative; values are lowercase SHA-256 digests.</summary>
public sealed record DesktopViewOffer(
    string SurfaceId,
    string Entry,
    string Assembly,
    IReadOnlyDictionary<string, string> Files,
    string Signer);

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

    /// <summary>Signed versions for this platform and host, newest first. Admission is rechecked at apply.</summary>
    public IReadOnlyList<string> Versions { get; init; } = [];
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

/// <summary>Stable domain refusal codes for module queries and typed installation. They keep
/// their own identity instead of collapsing into generic API errors.</summary>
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

    /// <summary>The configured registry is unsigned; typed install accepts signed registries only.</summary>
    public const string RegistryUnsigned = "module.registry-unsigned";

    /// <summary>The signed registry has no offer for the requested module or version range.</summary>
    public const string OfferNotFound = "module.offer-not-found";

    /// <summary>A registry offer has a kind or shape typed module install does not accept.</summary>
    public const string UnsupportedKind = "module.unsupported-kind";

    /// <summary>The install would replace an installed module with an older version.</summary>
    public const string Downgrade = "module.downgrade";

    /// <summary>The requested module cannot be resolved for this host or dependency set.</summary>
    public const string Incompatible = "module.incompatible";

    /// <summary>The signed registry offers no version for this host platform.</summary>
    public const string PlatformUnsupported = "module.platform-unsupported";

    /// <summary>The module or package is revoked by the verified revocation authority.</summary>
    public const string Revoked = "module.revoked";

    /// <summary>The requested id is reserved by the launcher release and cannot be installed.</summary>
    public const string ReservedId = "module.reserved-id";

    /// <summary>The requested id is bundled with the launcher and is managed by a launcher update.</summary>
    public const string Bundled = "module.bundled";

    /// <summary>The package is not signed; typed install accepts signed packages only.</summary>
    public const string PackageUnsigned = "module.package-unsigned";

    /// <summary>The package bytes do not match the signed registry offer or verified inventory.</summary>
    public const string PackageTampered = "module.package-tampered";

    /// <summary>Legacy guest-only refusal code retained for wire compatibility. Current placement
    /// allows ungranted third-party packages in-process and placement/generation activation failures
    /// use <see cref="ActivationFailed"/>.</summary>
    public const string GuestOnly = "module.guest-only";

    /// <summary>The verified official add-on inventory is missing or stale and cannot be refreshed.</summary>
    public const string OfficialInventoryUnavailable = "module.official-inventory-unavailable";

    /// <summary>An official add-on id is not approved by the current verified inventory.</summary>
    public const string OfficialNotApproved = "module.official-not-approved";

    /// <summary>The requested official add-on version is not the approved inventory version.</summary>
    public const string OfficialVersionUnmatched = "module.official-version-unmatched";

    /// <summary>The staged official add-on package failed exact inventory or signature admission.</summary>
    public const string OfficialPackageRejected = "module.official-package-rejected";

    /// <summary>The signed revocation feed could not be verified for the install decision.</summary>
    public const string RevocationUnavailable = "module.revocation-unavailable";

    /// <summary>The module packages were installed but the new generation did not activate them.</summary>
    public const string ActivationFailed = "module.activation-failed";

    /// <summary>The module was installed but the catalog reload failed; the previous generation stayed current.</summary>
    public const string ReloadFailed = "module.reload-failed";

    /// <summary>The module install failed before any durable change was committed.</summary>
    public const string InstallFailed = "module.install-failed";

    /// <summary>The unsandboxed grant store row is malformed or unreadable and fails closed.</summary>
    public const string UnsandboxedStoreInvalid = "module.unsandboxed.store-invalid";

    /// <summary>modules.placement=force-guest ignores every unsandboxed grant and fails closed.</summary>
    public const string UnsandboxedForceGuest = "module.unsandboxed.force-guest";

    /// <summary>The module role cannot use an unsandboxed grant (for example host release/bundled).</summary>
    public const string UnsandboxedUnsupported = "module.unsandboxed.unsupported";

    /// <summary>The reviewed unsandboxed plan changed before mutation; re-plan and retry.</summary>
    public const string UnsandboxedStale = "module.unsandboxed.stale";

    /// <summary>The exact module identity already holds an active unsandboxed grant.</summary>
    public const string UnsandboxedAlreadyGranted = "module.unsandboxed.already-granted";

    /// <summary>No active unsandboxed grant exists for the module id.</summary>
    public const string UnsandboxedNoGrant = "module.unsandboxed.no-grant";

    /// <summary>The module package identity could not be inspected or bound to a grant.</summary>
    public const string UnsandboxedPackageInvalid = "module.unsandboxed.package-invalid";

    /// <summary>The unsandboxed plan was refused for a typed reason.</summary>
    public const string UnsandboxedRefused = "module.unsandboxed.refused";

    /// <summary>The grant/revocation was durable but the daemon generation reload failed.</summary>
    public const string UnsandboxedReloadFailed = "module.unsandboxed.reload-failed";

    /// <summary>The CLI mutation was not explicitly confirmed by the operator.</summary>
    public const string UnsandboxedConfirmRequired = "module.unsandboxed.confirm-required";
}

/// <summary>Distinct consent scopes for changes to a profile's module packages.</summary>
public enum ModulePackageAction
{
    /// <summary>Install or upgrade from the signed registry. Never downgrade.</summary>
    Install,
    /// <summary>Explicitly select an exact registry version for an installed module.</summary>
    SwitchVersion,
    /// <summary>Load an installed module using normal admission and prompt checks.</summary>
    Enable,
    /// <summary>Stop loading this module without deleting it.</summary>
    Disable,
    /// <summary>Delete the package and retained copies, not game or profile data.</summary>
    Remove,
    /// <summary>Restore the retained package after verifying it again.</summary>
    Rollback,
}

/// <summary>Typed request to install one module from the configured signed registry. Only the
/// catalog identity, exact version or range are accepted; local paths and arbitrary URLs are not
/// part of this contract.</summary>
/// <param name="ModuleId">Registry module id; must be a safe module identifier.</param>
/// <param name="Version">Optional exact version. When omitted the newest compatible registry
/// offer in <paramref name="Range"/> is selected.</param>
/// <param name="Range">Optional version range constraining the selected offer.</param>
public sealed record ModuleInstallRequest(
    string ModuleId,
    string? Version = null,
    string? Range = null)
{
    /// <summary>Changing the action invalidates any consent for a previous plan.</summary>
    public ModulePackageAction Action { get; init; }
}

/// <summary>Read-only preflight of one typed module install. The host resolves the signed
/// registry offer, refreshes a missing or stale official-addon inventory when needed and reports
/// the exact module identity and effects a consent grant authorizes.</summary>
public sealed record ModuleInstallPlanView(
    string PlanId,
    string PlanHash,
    bool CanApply,
    IReadOnlyList<Effect> Effects,
    IReadOnlyList<EffectKind> RequiredGrants,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    string ModuleId,
    string ResolvedVersion,
    string PackageSha256,
    bool OfficialAddon,
    bool AlreadyInstalled,
    string? InstalledVersion,
    IReadOnlyList<string> Warnings)
    : EffectPlanView(PlanId, PlanHash, CanApply, Effects, RequiredGrants, Diagnostics)
{
    /// <summary>Action the host resolved and bound to this plan.</summary>
    public ModulePackageAction Action { get; init; }
}

/// <summary>Typed terminal outcome of a planned module install. It is truthful about durable
/// state and activation: <see cref="Installed"/> and <see cref="Changed"/> describe committed
/// package state, <see cref="Activated"/> is true only when the reloaded generation loaded the
/// module and its health is loaded, and <see cref="RestartRequired"/> notes when the installed
/// change did not take effect in the current generation.</summary>
public sealed record ModuleInstallOutcome(
    string ModuleId,
    string Version,
    string? PreviousVersion,
    bool Installed,
    bool Changed,
    bool Activated,
    bool RestartRequired,
    bool OfficialAddon,
    string CatalogGeneration,
    IReadOnlyList<ApiDiagnostic> ReloadDiagnostics,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Action that produced this outcome, including on post-commit failure.</summary>
    public ModulePackageAction Action { get; init; }
}

/// <summary>Read-only preflight of an unsandboxed execution grant or revocation. The plan binds
/// the exact module identity, digests, signer evidence, host platform, profile scope, current
/// placement policy and grant-store state; the caller must return the exact plan id/hash and all
/// required effects before anything is written.</summary>
public sealed record ModuleUnsandboxedPlanView(
    string PlanId,
    string PlanHash,
    bool CanApply,
    IReadOnlyList<Effect> Effects,
    IReadOnlyList<EffectKind> RequiredGrants,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    string Action,
    string ModuleId,
    string Version,
    string CanonicalDescriptorDigest,
    string TreeDigest,
    string PackageSha256,
    string Assembly,
    string Verification,
    string? SignerId,
    string? SignerSha256,
    string PlatformRid,
    string ProfileScope,
    string PlacementPolicy,
    string Role,
    string Placement,
    string GrantState,
    string? GrantId,
    DateTimeOffset? GrantExpiresAt,
    string? RefusalCode,
    string? RefusalMessage,
    IReadOnlyList<string> Risks,
    IReadOnlyList<string> Warnings)
    : EffectPlanView(PlanId, PlanHash, CanApply, Effects, RequiredGrants, Diagnostics);

/// <summary>Typed terminal outcome of a planned unsandboxed grant or revocation. The durable
/// grant/tombstone state is reported truthfully even when a daemon generation reload fails.</summary>
public sealed record ModuleUnsandboxedOutcome(
    string Action,
    string ModuleId,
    string Version,
    bool Granted,
    bool Revoked,
    string? GrantId,
    string State,
    bool Changed,
    bool Activated,
    bool RestartRequired,
    string CatalogGeneration,
    IReadOnlyList<ApiDiagnostic> ReloadDiagnostics,
    IReadOnlyList<string> Warnings);

/// <summary>Installed module, audit, registry, typed install and application-install trigger
/// surfaces added across application API minors 1–3. Implementations without module or trigger
/// support inherit the fail-closed default methods so additive interface growth never invents
/// data or executes code.</summary>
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

    /// <summary>Plans one typed module install against the configured signed registry and the
    /// verified official-addon authority. Refusals use stable <see cref="ModuleErrorCodes"/>
    /// identities; the returned plan binds the resolved offer and all effects a consent grant must
    /// authorize.</summary>
    Task<ModuleInstallPlanView> PlanModuleInstallAsync(
        ModuleInstallRequest request, CancellationToken ct = default) =>
        throw Unavailable();

    /// <summary>Starts one planned module install operation after validating a matching consent
    /// grant, idempotency key and re-planned host state under lock. Installation commits package
    /// state through the existing journaled management path and then reloads the daemon
    /// generation; a reload failure keeps the previous generation current and returns a typed
    /// installed-but-not-activated failure.</summary>
    Task<OperationHandle<ModuleInstallOutcome>> InstallModuleAsync(
        ModuleInstallRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        throw Unavailable();

    /// <summary>Plans one per-module, per-profile unsandboxed execution grant. The plan binds the
    /// exact module identity, digests, signer evidence, host platform RID, profile scope, current
    /// placement policy and grant state; it requires Write and Execute consent effects. A missing,
    /// malformed, mismatched or force-guest state returns a non-applicable plan with a typed
    /// diagnostic rather than inventing an in-process fallback.</summary>
    Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedGrantAsync(
        string moduleId,
        CancellationToken ct = default) =>
        throw Unavailable();

    /// <summary>Starts one planned unsandboxed grant after validating a consent grant matching
    /// the exact re-planned id/hash and both Write and Execute effects under the mutation lock.
    /// Stale identity/state or force-guest refuses before any durable write; a reload failure rolls
    /// the new grant back when practical.</summary>
    Task<OperationHandle<ModuleUnsandboxedOutcome>> GrantModuleUnsandboxedAsync(
        string moduleId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        throw Unavailable();

    /// <summary>Plans one durable revocation (tombstone) of the active unsandboxed grant for a
    /// module id. The plan requires Write and Execute consent effects because a reload drops the
    /// in-process placement.</summary>
    Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedRevokeAsync(
        string moduleId,
        CancellationToken ct = default) =>
        throw Unavailable();

    /// <summary>Starts one planned unsandboxed revocation after validating a matching consent
    /// grant. The tombstone remains durable even when the generation reload is deferred.</summary>
    Task<OperationHandle<ModuleUnsandboxedOutcome>> RevokeModuleUnsandboxedAsync(
        string moduleId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default) =>
        throw Unavailable();

    /// <summary>Reads the host's bounded, ordinal-sorted snapshot of detected closed
    /// application-install trigger ids together with its observation time and cache flag. Triggers
    /// are advisory discovery suggestions only and never authorize installation or execution.
    /// <paramref name="refresh"/> bypasses a fresh host cache; the default uses the cached
    /// observation inside its TTL.</summary>
    Task<ApplicationInstallTriggerSnapshot> QueryApplicationInstallTriggersAsync(
        bool refresh = false, CancellationToken ct = default) =>
        throw Unavailable(
            "application-triggers",
            "This application API implementation does not provide application-install trigger snapshots.");

    private static ApiException Unavailable(
        string capability = "modules",
        string message = "This application API implementation does not provide module queries or typed module installation.") =>
        new(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            message,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = capability,
            }));
}
