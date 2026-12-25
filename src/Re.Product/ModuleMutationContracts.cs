using Re.Product.Api;

namespace Re.Product;

/// <summary>Host-side observation of one typed module install preflight. It binds the resolved
/// signed-registry offer, the current installed version and the effects a consent grant authorizes;
/// it never carries a grant or grants code execution by itself.</summary>
public sealed record ModuleInstallObservation(
    string ModuleId,
    string ResolvedVersion,
    string PackageSha256,
    bool OfficialAddon,
    bool AlreadyInstalled,
    string? InstalledVersion,
    bool RequiresNetwork,
    bool RequiresWrite,
    bool RequiresActivation,
    string Fingerprint,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Every package selected by the signed-registry resolution, ordered by module id.
    /// It includes dependency closure members that commit or activate alongside the requested
    /// module; an empty list is treated as the single requested selection.</summary>
    public IReadOnlyList<ModuleInstallSelection> Selections { get; init; } = [];
}

/// <summary>One resolved package identity bound into a typed module install plan. Activation is
/// true when the host expects the selection to load after a durable commit through host placement
/// (in-process or guest); the flag name is retained for wire compatibility.</summary>
public sealed record ModuleInstallSelection(
    string ModuleId,
    string Version,
    string PackageSha256,
    bool OfficialAddon,
    bool ActivateInProcess);

/// <summary>Host-side execution result of a planned module install. A successful durable install
/// that failed to reload or activate reports the truthful package state together with the typed
/// error instead of pretending activation succeeded.</summary>
public sealed record ModuleInstallExecution(
    ModuleInstallOutcome Outcome,
    ApiError? Error);

/// <summary>Product-layer seam for typed module installation implemented by the launcher host.
/// It validates the request against the configured signed registry and official-addon authority,
/// reuses the existing module management staging/commit path and owns the post-commit generation
/// reload. A missing source fails closed at the typed API with
/// <c>api.capability-unavailable</c>.</summary>
public interface IModuleMutationSource
{
    /// <summary>Resolves one install request against the signed registry and official-addon
    /// authority without committing package state. Refusals surface as typed
    /// <see cref="ApiException"/> values with stable <see cref="ModuleErrorCodes"/> identities.
    /// Cancellation must be honored and propagated.</summary>
    Task<ModuleInstallObservation> PlanInstallAsync(
        ModuleInstallRequest request, CancellationToken ct = default);

    /// <summary>Re-validates the planned install under the host mutation lock and, when it still
    /// matches <paramref name="observation"/>, commits the package through the existing module
    /// management path and reloads the generation. A stale observation is refused with
    /// <c>consent.plan-mismatch</c> before any mutation. A post-commit reload or activation
    /// failure returns a truthful installed-but-not-activated result carrying a typed error.</summary>
    Task<ModuleInstallExecution> InstallAsync(
        ModuleInstallRequest request,
        ModuleInstallObservation observation,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<bool>> confirmAccess,
        CancellationToken ct = default);
}

/// <summary>Host-side observation of one unsandboxed grant/revocation preflight. It binds the
/// exact module identity, digests, signer evidence, host platform, profile scope, placement policy
/// and grant state; it never carries consent or grants execution by itself.</summary>
public sealed record ModuleUnsandboxedObservation(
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
    bool CanApply,
    string? RefusalCode,
    string? RefusalMessage,
    string Fingerprint,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Risks);

/// <summary>Host-side execution result of one planned unsandboxed mutation.</summary>
public sealed record ModuleUnsandboxedExecution(
    ModuleUnsandboxedOutcome Outcome,
    ApiError? Error);

/// <summary>Product-layer seam for planned unsandboxed grant/revocation implemented by the
/// launcher host over the durable profile-scoped grant store and generation reload. A missing
/// source fails closed at the typed API with <c>api.capability-unavailable</c>.</summary>
public interface IModuleUnsandboxedGrantSource
{
    /// <summary>Resolves one grant preflight without writing durable state.</summary>
    Task<ModuleUnsandboxedObservation> PlanGrantAsync(
        string moduleId, CancellationToken ct = default);

    /// <summary>Re-plans under the host mutation lock and, when still matching
    /// <paramref name="observation"/>, writes the durable grant and reloads the generation. A
    /// reload failure rolls the new grant back when practical.</summary>
    Task<ModuleUnsandboxedExecution> GrantAsync(
        string moduleId,
        ModuleUnsandboxedObservation observation,
        CancellationToken ct = default);

    /// <summary>Resolves one revocation preflight without writing durable state.</summary>
    Task<ModuleUnsandboxedObservation> PlanRevokeAsync(
        string moduleId, CancellationToken ct = default);

    /// <summary>Re-plans under the host mutation lock and, when still matching
    /// <paramref name="observation"/>, writes the durable revocation tombstone and reloads. The
    /// tombstone remains durable when the reload is deferred or fails.</summary>
    Task<ModuleUnsandboxedExecution> RevokeAsync(
        string moduleId,
        ModuleUnsandboxedObservation observation,
        CancellationToken ct = default);
}
