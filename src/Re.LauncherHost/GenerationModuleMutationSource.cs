using System.Globalization;
using Re.Application.Api;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.LauncherHost;

/// <summary>Observation returned by the generation manager after a module-install reload. It is
/// captured while the switch gate is still held so the load/health facts describe the generation
/// that actually became current.</summary>
internal sealed record ModuleActivationObservation(
    string ModuleId,
    string Version,
    string? HealthState,
    IReadOnlyList<string> HealthErrors)
{
    internal bool Healthy => HealthState is null or "loaded";
}

internal sealed record ModuleInstallReloadObservation(
    string CatalogGeneration,
    string CatalogDigest,
    string TrustMode,
    string ModuleContractVersion,
    IReadOnlyList<string> ChangedModules,
    bool Loaded,
    string? LoadedVersion,
    string? HealthState,
    IReadOnlyList<string> HealthErrors)
{
    /// <summary>Every module loaded into the generation that became current, with its observed
    /// health. It lets the installer verify activation for every selected package rather than
    /// only the requested root.</summary>
    public IReadOnlyList<ModuleActivationObservation> Modules { get; init; } = [];

    internal ModuleActivationObservation? Find(string moduleId) =>
        Modules.FirstOrDefault(module =>
            string.Equals(module.ModuleId, moduleId, StringComparison.Ordinal));
}

/// <summary>Host implementation of <see cref="IModuleMutationSource"/> bound to one fresh host
/// runtime and module-management composition. It resolves only signed registry offers, enforces
/// the verified official-addon authority (refreshing a missing or stale inventory through the
/// single-flight host service as a consent-visible network preflight), reuses the existing
/// <see cref="ModuleManagementOperations"/> staging/transaction/commit path and triggers the
/// daemon generation reload after durable commit. It never accepts paths or arbitrary URLs.
/// Third-party modules are installed and activated through the same path as official add-ons;
/// host placement policy decides whether the reloaded generation runs them in-process or in the
/// guest.</summary>
internal sealed class GenerationModuleMutationSource : IModuleMutationSource, IModuleUnsandboxedGrantSource
{
    private readonly HostRuntime _runtime;
    private readonly ModuleDeployment _deployment;
    private readonly ModuleServices _services;
    private readonly ModuleCatalogSnapshot _catalog;
    private readonly TimeProvider _time;
    private readonly Func<string> _currentCatalogGeneration;
    private readonly Func<string, string, IGuestGrantConsent?, CancellationToken, Task<ModuleInstallReloadObservation>> _reload;
    private readonly Func<string, string, bool> _isLoadedInCurrentGeneration;
    private readonly SemaphoreSlim _mutationGate;
    private readonly GenerationModuleCatalogSource _inventory;

    internal GenerationModuleMutationSource(
        HostRuntime runtime,
        ModuleDeployment deployment,
        ModuleServices services,
        ModuleCatalogSnapshot catalog,
        GenerationModuleCatalogSource inventory,
        TimeProvider time,
        Func<string> currentCatalogGeneration,
        Func<string, string, IGuestGrantConsent?, CancellationToken, Task<ModuleInstallReloadObservation>> reload,
        Func<string, string, bool> isLoadedInCurrentGeneration)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _deployment = deployment ?? throw new ArgumentNullException(nameof(deployment));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _inventory = inventory;
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _currentCatalogGeneration = currentCatalogGeneration
            ?? throw new ArgumentNullException(nameof(currentCatalogGeneration));
        _reload = reload ?? throw new ArgumentNullException(nameof(reload));
        _isLoadedInCurrentGeneration = isLoadedInCurrentGeneration
            ?? throw new ArgumentNullException(nameof(isLoadedInCurrentGeneration));
        _mutationGate = runtime.ModuleMutationGate;
    }

    /// <inheritdoc />
    public async Task<ModuleInstallObservation> PlanInstallAsync(
        ModuleInstallRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var planned = await PlanCoreAsync(request, ct).ConfigureAwait(false);
        return planned.Observation;
    }

    /// <inheritdoc />
    public async Task<ModuleInstallExecution> InstallAsync(
        ModuleInstallRequest request,
        ModuleInstallObservation observation,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<bool>> confirmAccess,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(observation);
        await _mutationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var planned = await PlanCoreAsync(request, ct).ConfigureAwait(false);
            if (!string.Equals(
                    planned.Observation.Fingerprint,
                    observation.Fingerprint,
                    StringComparison.Ordinal))
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.ConsentPlanMismatch,
                    "The module install plan changed before mutation; re-plan and re-consent.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = observation.ModuleId,
                        ["plannedFingerprint"] = observation.Fingerprint,
                        ["currentFingerprint"] = planned.Observation.Fingerprint,
                    }));
            }

            var local = request.Action is not (ModulePackageAction.Install or ModulePackageAction.SwitchVersion);
            if (!local && planned.AlreadyInstalled && !planned.Observation.RequiresActivation)
            {
                var loaded = _isLoadedInCurrentGeneration(
                    planned.Observation.ModuleId, planned.Observation.ResolvedVersion);
                var noOp = new ModuleInstallOutcome(
                    planned.Observation.ModuleId,
                    planned.Observation.ResolvedVersion,
                    planned.InstalledVersion,
                    Installed: false,
                    Changed: false,
                    Activated: loaded,
                    RestartRequired: planned.OfficialAddon && !loaded,
                    OfficialAddon: planned.OfficialAddon,
                    CatalogGeneration: CurrentCatalogGeneration(),
                    ReloadDiagnostics: [],
                    Warnings: planned.Warnings);
                return new ModuleInstallExecution(noOp, null);
            }

            _inventory.CaptureInventory();
            var installed = false;
            var changed = false;
            IReadOnlyList<string> warnings = planned.Warnings;
            if (local)
            {
                var management = new ModuleManagementOperations(
                    _deployment with { OfficialAddons = planned.Authority }, _services);
                var result = await management.ApplyMaintenanceAsync(request, observation, ct).ConfigureAwait(false);
                if (!result.Succeeded)
                    throw MapInstallFailure(result, observation);
                installed = request.Action == ModulePackageAction.Rollback;
                changed = true;
            }
            else if (!planned.AlreadyInstalled)
            {
                var expectedResolution = planned.Observation.Selections.ToDictionary(
                    selection => selection.ModuleId,
                    selection => (selection.Version, selection.PackageSha256), StringComparer.Ordinal);
                var management = new ModuleManagementOperations(
                    _deployment with { OfficialAddons = planned.Authority }, _services);
                var result = await management.InstallRegistryOfferForApiAsync(
                    planned.Observation.ModuleId, planned.EffectiveRange,
                    expectedVersion: planned.Observation.ResolvedVersion,
                    expectedSha256: planned.Observation.PackageSha256,
                    requireSignedProvenance: true, requireSignedPackages: true, ct, expectedResolution,
                    switchVersion: request.Action == ModulePackageAction.SwitchVersion)
                    .ConfigureAwait(false);
                if (!result.Succeeded)
                    throw MapInstallFailure(result, planned.Observation);
                var view = result.Payload as ModuleRegistryInstallView;
                var packages = view?.Packages ?? [];
                installed = packages.Any(package => string.Equals(
                    package.Id, planned.Observation.ModuleId, StringComparison.Ordinal));
                changed = packages.Count > 0;
                warnings = MergeWarnings(planned.Warnings, view?.Warnings);
            }

            if (!changed && !planned.Observation.RequiresActivation)
            {
                var loaded = _isLoadedInCurrentGeneration(
                    planned.Observation.ModuleId, planned.Observation.ResolvedVersion);
                var skippedOutcome = new ModuleInstallOutcome(
                    planned.Observation.ModuleId,
                    planned.Observation.ResolvedVersion,
                    planned.InstalledVersion,
                    Installed: false,
                    Changed: false,
                    Activated: loaded,
                    RestartRequired: planned.OfficialAddon && !loaded,
                    OfficialAddon: planned.OfficialAddon,
                    CatalogGeneration: CurrentCatalogGeneration(),
                    ReloadDiagnostics: [],
                    Warnings: warnings);
                return new ModuleInstallExecution(skippedOutcome, null);
            }

            ModuleManagementOperations.InvalidateCatalogReadModels(_runtime.Paths);
            ModuleInstallReloadObservation reload;
            var declined = false;
            try
            {
                // Only this operation's selected packages may prompt. A generation rebuild also
                // encounters unrelated, previously declined packages; those stay inactive.
                var consent = new PromptSandboxGrantConsent(_runtime.Paths, null, async (manifest, lines) =>
                {
                    if (!planned.Observation.Selections.Any(item => item.ModuleId == manifest.Id
                            && item.Version == manifest.Version && item.ActivateInProcess))
                        return false;
                    if (await confirmAccess(manifest.Id, lines, ct).ConfigureAwait(false)) return true;
                    declined = true;
                    return false;
                });
                reload = await _reload(
                        planned.Observation.ModuleId,
                        planned.Observation.ResolvedVersion,
                        consent,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return ReloadFailure(
                    planned,
                    installed,
                    changed,
                    warnings,
                    exception, local);
            }

            var selections = planned.Observation.Selections;
            var activatingSelections = selections.Count > 0
                ? selections.Where(selection => selection.ActivateInProcess).ToArray()
                : planned.OfficialAddon && !planned.AlreadyInstalled
                    ? [new ModuleInstallSelection(
                        planned.Observation.ModuleId,
                        planned.Observation.ResolvedVersion,
                        planned.Observation.PackageSha256,
                        OfficialAddon: true,
                        ActivateInProcess: true)]
                    : [];
            var reloadDiagnostics = new List<ApiDiagnostic>
            {
                new(
                    "module.install.reload-completed",
                    ApiSeverity.Info,
                    $"Catalog generation '{reload.CatalogGeneration}' was published after the module change.",
                    Details: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["generation"] = reload.CatalogGeneration,
                        ["changedModules"] = string.Join(",", reload.ChangedModules),
                    }),
            };
            if (request.Action is ModulePackageAction.Disable or ModulePackageAction.Remove
                && reload.Find(observation.ModuleId) is not null)
                return ReloadFailure(planned, installed, changed, warnings,
                    new InvalidOperationException("The module is still loaded."), local);
            var activationFailures = activatingSelections
                .Where(selection => !IsActivated(reload, selection.ModuleId, selection.Version))
                .ToArray();
            if (activationFailures.Length > 0)
            {
                var rootObserved = reload.Find(planned.Observation.ModuleId);
                var failedModules = string.Join(
                    ",",
                    activationFailures.Select(selection => selection.ModuleId));
                var details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = planned.Observation.ModuleId,
                    ["version"] = planned.Observation.ResolvedVersion,
                    ["generation"] = reload.CatalogGeneration,
                    ["loadedVersion"] = rootObserved?.Version ?? string.Empty,
                    ["healthState"] = rootObserved?.HealthState ?? "not-loaded",
                    ["failedModules"] = failedModules,
                    ["errors"] = ApiRedaction.RedactText(string.Join("; ", reload.HealthErrors)),
                };
                var diagnostic = new ApiDiagnostic(
                    ModuleErrorCodes.ActivationFailed,
                    ApiSeverity.Error,
                    declined ? "Access was declined. Choose Enable in Installed to try again."
                        : "The module change was saved, but not every selected module could start.",
                    Details: details);
                reloadDiagnostics.Add(diagnostic);
                var failedOutcome = new ModuleInstallOutcome(
                    planned.Observation.ModuleId,
                    planned.Observation.ResolvedVersion,
                    planned.InstalledVersion,
                    Installed: installed,
                    Changed: changed,
                    Activated: false,
                    RestartRequired: false,
                    OfficialAddon: planned.OfficialAddon,
                    CatalogGeneration: reload.CatalogGeneration,
                    ReloadDiagnostics: reloadDiagnostics,
                    Warnings: warnings);
                return new ModuleInstallExecution(
                    failedOutcome,
                    new ApiError(
                        ModuleErrorCodes.ActivationFailed,
                        diagnostic.Message,
                        details,
                        [diagnostic]));
            }

            var rootActivated = IsActivated(
                reload,
                planned.Observation.ModuleId,
                planned.Observation.ResolvedVersion);
            var activated = rootActivated;
            var outcome = new ModuleInstallOutcome(
                planned.Observation.ModuleId,
                planned.Observation.ResolvedVersion,
                planned.InstalledVersion,
                Installed: installed,
                Changed: changed,
                Activated: activated,
                RestartRequired: false,
                OfficialAddon: planned.OfficialAddon,
                CatalogGeneration: reload.CatalogGeneration,
                ReloadDiagnostics: reloadDiagnostics,
                Warnings: warnings);
            return new ModuleInstallExecution(outcome, null);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ModuleUnsandboxedObservation> PlanGrantAsync(
        string moduleId, CancellationToken ct = default)
    {
        var id = (moduleId ?? string.Empty).Trim();
        if (id.Length == 0)
            throw InvalidRequest("'moduleId' is required.");
        if (!ModuleManagementOperations.IsSafeModuleId(id))
            throw InvalidRequest($"Module id '{id}' is not a safe module identifier.");
        var management = new ModuleManagementOperations(
            _deployment,
            _services,
            releaseAuthority: _runtime.ReleaseAuthority);
        var planned = await management.BuildUnsandboxedPlanCoreAsync(id, false, ct)
            .ConfigureAwait(false);
        return ToUnsandboxedObservation(planned.Plan);
    }

    /// <inheritdoc />
    public async Task<ModuleUnsandboxedExecution> GrantAsync(
        string moduleId,
        ModuleUnsandboxedObservation observation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        await _mutationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var management = new ModuleManagementOperations(
                _deployment,
                _services,
                releaseAuthority: _runtime.ReleaseAuthority);
            var replanned = (await management.BuildUnsandboxedPlanCoreAsync(
                    moduleId, false, ct).ConfigureAwait(false)).Plan;
            if (!string.Equals(replanned.Fingerprint, observation.Fingerprint, StringComparison.Ordinal))
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.ConsentPlanMismatch,
                    "The unsandboxed grant plan changed before mutation; re-plan and re-consent.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = moduleId,
                        ["plannedFingerprint"] = observation.Fingerprint,
                        ["currentFingerprint"] = replanned.Fingerprint,
                    }));
            }
            if (!replanned.CanApply)
            {
                throw new ApiException(new ApiError(
                    replanned.RefusalCode ?? ModuleErrorCodes.UnsandboxedRefused,
                    replanned.RefusalMessage ?? "The unsandboxed grant cannot be applied.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = moduleId,
                    },
                    replanned.Diagnostics));
            }
            _inventory.CaptureInventory();
            var apply = await management.ApplyUnsandboxedGrantAsync(
                replanned,
                ModuleUnsandboxedGrantRecord.Actor("api"),
                ct).ConfigureAwait(false);
            if (!apply.Succeeded || apply.CurrentRecord is null)
            {
                throw new ApiException(new ApiError(
                    apply.ErrorCode ?? ModuleErrorCodes.UnsandboxedRefused,
                    apply.ErrorMessage ?? "The unsandboxed grant could not be stored.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = moduleId,
                    }));
            }
            ModuleInstallReloadObservation reload;
            try
            {
                reload = await _reload(moduleId, replanned.Version, null, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                var rollbackError = await management.RollbackUnsandboxedGrantAsync(
                    replanned.ProfileScope,
                    apply.PreviousRecord,
                    apply.GrantId,
                    CancellationToken.None).ConfigureAwait(false);
                var reason = ApiRedaction.RedactText(exception.Message);
                var details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = moduleId,
                    ["version"] = replanned.Version,
                    ["grantId"] = apply.GrantId ?? string.Empty,
                    ["granted"] = "false",
                    ["rolledBack"] = rollbackError is null ? "true" : "false",
                    ["reason"] = reason,
                };
                var diagnostic = new ApiDiagnostic(
                    ModuleErrorCodes.UnsandboxedReloadFailed,
                    ApiSeverity.Error,
                    "The unsandboxed grant was rolled back because the daemon generation reload failed.",
                    Details: details);
                var reloadDiagnostics = new List<ApiDiagnostic> { diagnostic };
                if (rollbackError is not null)
                {
                    reloadDiagnostics.Add(new ApiDiagnostic(
                        "module.unsandboxed.rollback-failed",
                        ApiSeverity.Warning,
                        rollbackError));
                }
                var failed = new ModuleUnsandboxedOutcome(
                    "grant",
                    moduleId,
                    replanned.Version,
                    Granted: false,
                    Revoked: false,
                    GrantId: null,
                    State: apply.PreviousRecord is null
                        ? "none"
                        : ModuleUnsandboxedGrantRecord.Validate(
                            apply.PreviousRecord,
                            replanned.ProfileScope,
                            out _)
                            ? apply.PreviousRecord.StateForModule(moduleId, DateTimeOffset.UtcNow)
                            : "invalid",
                    Changed: false,
                    Activated: false,
                    RestartRequired: false,
                    CatalogGeneration: CurrentCatalogGeneration(),
                    ReloadDiagnostics: reloadDiagnostics,
                    Warnings: replanned.Warnings);
                return new ModuleUnsandboxedExecution(
                    failed,
                    new ApiError(ModuleErrorCodes.UnsandboxedReloadFailed, diagnostic.Message, details, reloadDiagnostics));
            }
            var observed = reload.Find(moduleId);
            var activated = observed is not null
                && string.Equals(observed.Version, replanned.Version, StringComparison.Ordinal)
                && observed.Healthy;
            var diagnostics = new List<ApiDiagnostic>
            {
                new(
                    "module.unsandboxed.grant-activated",
                    ApiSeverity.Info,
                    $"Unsandboxed grant activated module '{moduleId}' {replanned.Version} in catalog "
                    + $"generation '{reload.CatalogGeneration}'.",
                    Details: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = moduleId,
                        ["grantId"] = apply.GrantId ?? string.Empty,
                        ["generation"] = reload.CatalogGeneration,
                        ["activated"] = activated ? "true" : "false",
                    }),
            };
            var outcome = new ModuleUnsandboxedOutcome(
                "grant",
                moduleId,
                replanned.Version,
                Granted: true,
                Revoked: false,
                GrantId: apply.GrantId,
                State: ModuleUnsandboxedGrant.ActiveState,
                Changed: apply.Changed,
                Activated: activated,
                RestartRequired: false,
                CatalogGeneration: reload.CatalogGeneration,
                ReloadDiagnostics: diagnostics,
                Warnings: replanned.Warnings);
            return new ModuleUnsandboxedExecution(outcome, null);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ModuleUnsandboxedObservation> PlanRevokeAsync(
        string moduleId, CancellationToken ct = default)
    {
        var id = (moduleId ?? string.Empty).Trim();
        if (id.Length == 0)
            throw InvalidRequest("'moduleId' is required.");
        if (!ModuleManagementOperations.IsSafeModuleId(id))
            throw InvalidRequest($"Module id '{id}' is not a safe module identifier.");
        var management = new ModuleManagementOperations(
            _deployment,
            _services,
            releaseAuthority: _runtime.ReleaseAuthority);
        var planned = await management.BuildUnsandboxedPlanCoreAsync(id, true, ct)
            .ConfigureAwait(false);
        return ToUnsandboxedObservation(planned.Plan);
    }

    /// <inheritdoc />
    public async Task<ModuleUnsandboxedExecution> RevokeAsync(
        string moduleId,
        ModuleUnsandboxedObservation observation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        await _mutationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var management = new ModuleManagementOperations(
                _deployment,
                _services,
                releaseAuthority: _runtime.ReleaseAuthority);
            var replanned = (await management.BuildUnsandboxedPlanCoreAsync(
                    moduleId, true, ct).ConfigureAwait(false)).Plan;
            if (!string.Equals(replanned.Fingerprint, observation.Fingerprint, StringComparison.Ordinal))
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.ConsentPlanMismatch,
                    "The unsandboxed revocation plan changed before mutation; re-plan and re-consent.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = moduleId,
                        ["plannedFingerprint"] = observation.Fingerprint,
                        ["currentFingerprint"] = replanned.Fingerprint,
                    }));
            }
            if (!replanned.CanApply)
            {
                throw new ApiException(new ApiError(
                    replanned.RefusalCode ?? ModuleErrorCodes.UnsandboxedNoGrant,
                    replanned.RefusalMessage ?? "The unsandboxed revocation cannot be applied.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = moduleId,
                    },
                    replanned.Diagnostics));
            }
            var apply = await management.ApplyUnsandboxedRevokeAsync(
                replanned,
                ModuleUnsandboxedGrantRecord.Actor("api"),
                ct).ConfigureAwait(false);
            if (!apply.Succeeded || apply.CurrentRecord is null)
            {
                throw new ApiException(new ApiError(
                    apply.ErrorCode ?? ModuleErrorCodes.UnsandboxedNoGrant,
                    apply.ErrorMessage ?? "The unsandboxed grant could not be revoked.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = moduleId,
                    }));
            }
            try
            {
                var reload = await _reload(moduleId, replanned.Version, null, ct).ConfigureAwait(false);
                var diagnostics = new List<ApiDiagnostic>
                {
                    new(
                        "module.unsandboxed.revoked",
                        ApiSeverity.Info,
                        $"Unsandboxed grant for module '{moduleId}' was revoked and catalog "
                        + $"generation '{reload.CatalogGeneration}' was published.",
                        Details: new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["moduleId"] = moduleId,
                            ["grantId"] = replanned.GrantId ?? string.Empty,
                            ["generation"] = reload.CatalogGeneration,
                        }),
                };
                var outcome = new ModuleUnsandboxedOutcome(
                    "revoke",
                    moduleId,
                    replanned.Version,
                    Granted: false,
                    Revoked: true,
                    GrantId: replanned.GrantId,
                    State: ModuleUnsandboxedGrant.RevokedState,
                    Changed: apply.Changed,
                    Activated: false,
                    RestartRequired: false,
                    CatalogGeneration: reload.CatalogGeneration,
                    ReloadDiagnostics: diagnostics,
                    Warnings: replanned.Warnings);
                return new ModuleUnsandboxedExecution(outcome, null);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Revocation is a durable tombstone; a failed reload never undoes it.
                var reason = ApiRedaction.RedactText(exception.Message);
                var details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = moduleId,
                    ["version"] = replanned.Version,
                    ["grantId"] = replanned.GrantId ?? string.Empty,
                    ["revoked"] = "true",
                    ["restartRequired"] = "true",
                    ["reason"] = reason,
                };
                var diagnostic = new ApiDiagnostic(
                    ModuleErrorCodes.UnsandboxedReloadFailed,
                    ApiSeverity.Error,
                    "The unsandboxed grant was revoked durably, but the generation reload failed; "
                    + "the previous generation stays current until restart.",
                    Details: details);
                var outcome = new ModuleUnsandboxedOutcome(
                    "revoke",
                    moduleId,
                    replanned.Version,
                    Granted: false,
                    Revoked: true,
                    GrantId: replanned.GrantId,
                    State: ModuleUnsandboxedGrant.RevokedState,
                    Changed: apply.Changed,
                    Activated: false,
                    RestartRequired: true,
                    CatalogGeneration: CurrentCatalogGeneration(),
                    ReloadDiagnostics: [diagnostic],
                    Warnings: replanned.Warnings);
                return new ModuleUnsandboxedExecution(
                    outcome,
                    new ApiError(ModuleErrorCodes.UnsandboxedReloadFailed, diagnostic.Message, details, [diagnostic]));
            }
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private static ModuleUnsandboxedObservation ToUnsandboxedObservation(ModuleUnsandboxedPlan plan) =>
        new(
            plan.Action,
            plan.ModuleId,
            plan.Version,
            plan.CanonicalDescriptorDigest,
            plan.TreeDigest,
            plan.PackageSha256,
            plan.Assembly,
            plan.Verification,
            plan.SignerId,
            plan.SignerSha256,
            plan.PlatformRid,
            plan.ProfileScope,
            plan.Policy,
            plan.Role,
            plan.Placement,
            plan.GrantState,
            plan.GrantId,
            plan.GrantExpiresAt,
            plan.CanApply,
            plan.RefusalCode,
            plan.RefusalMessage,
            plan.Fingerprint,
            plan.Diagnostics,
            plan.Warnings,
            plan.Risks);

    private async Task<PlannedInstall> PlanMaintenanceAsync(ModuleInstallRequest request, CancellationToken ct)
    {
        var id = request.ModuleId;
        var state = new ModulePackageState(_deployment);
        if (!state.Managed.TryGetValue(id, out var current))
            throw Refusal(ModuleErrorCodes.NotFound, $"No unique user-installed package named '{id}' was found.");
        var official = ModuleManagementOperations.HasOfficialAddonHistory(_deployment.Root, id);
        var authority = _deployment.OfficialAddons;
        var directory = current.Directory;
        var disabled = ModulePackageState.IsDisabled(_deployment.Root, id);
        var rollback = request.Action == ModulePackageAction.Rollback;
        var activate = request.Action == ModulePackageAction.Enable || rollback && !disabled;
        IEnumerable<ModuleRequirement>? requirements = null;
        if (rollback)
        {
            if (official) authority = await ResolveOfficialAuthorityAsync(ct).ConfigureAwait(false);
            var management = new ModuleManagementOperations(_deployment with { OfficialAddons = authority }, _services);
            var backup = management.Retained(id);
            if (backup is null || backup.Version != request.Version
                || !ModuleManifestReader.TryRead(backup.Directory, out var manifest, out _))
                throw Refusal(ModuleErrorCodes.Incompatible, $"No approved retained copy of '{id}' {request.Version} is available.");
            directory = backup.Directory;
            requirements = ModuleManagementOperations.RestoredRequirements(manifest, backup.ReceiptPath);
        }
        if (state.ValidateChange(id, request.Action, request.Version, requirements) is { } reason)
            throw Refusal(ModuleErrorCodes.Incompatible, reason);
        var digest = ModuleManagementOperations.ManifestDigest(directory);
        var selections = new List<ModuleInstallSelection> { new(id, request.Version!, digest, official, activate) };
        if (request.Action == ModulePackageAction.Enable)
        {
            foreach (var dependency in state.RequiredPackages(id).OrderBy(package => package.Id, StringComparer.Ordinal))
            {
                if (_isLoadedInCurrentGeneration(dependency.Id, dependency.Version)) continue;
                if (ModulePackageState.IsDisabled(_deployment.Root, dependency.Id))
                    throw Refusal(ModuleErrorCodes.Incompatible, $"Enable '{dependency.Id}' first.");
                selections.Add(new ModuleInstallSelection(dependency.Id, dependency.Version,
                    ModuleManagementOperations.ManifestDigest(dependency.Directory),
                    ModuleManagementOperations.HasOfficialAddonHistory(_deployment.Root, dependency.Id), true));
            }
        }
        var fingerprint = EffectPlanner.Fingerprint("module.maintenance", request.Action.ToString(), id,
            current.Version, current.Sha256, request.Version!, digest, disabled ? "disabled" : "enabled",
            string.Join(";", selections.Select(item => $"{item.ModuleId}|{item.Version}|{item.PackageSha256}")));
        var observation = new ModuleInstallObservation(id, request.Version!, digest, official,
            true, current.Version, rollback, true, activate, fingerprint, [], [])
        {
            Selections = selections,
        };
        return new PlannedInstall(observation, string.Empty, authority, official, true, current.Version, []);
    }

    private async Task<PlannedInstall> PlanCoreAsync(
        ModuleInstallRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = (request.ModuleId ?? string.Empty).Trim();
        if (id.Length == 0)
            throw InvalidRequest("'ModuleId' is required.");
        if (!ModuleManagementOperations.IsSafeModuleId(id))
        {
            throw InvalidRequest(
                $"Module id '{id}' is not a safe module identifier; local paths and arbitrary URLs "
                + "are not accepted by the typed module install API.");
        }
        if (_runtime.ReleaseAuthority?.IsReservedId(id) == true
            || _runtime.OfficialAddonReservedIds.Contains(id))
        {
            throw Refusal(
                ModuleErrorCodes.ReservedId,
                $"Module id '{id}' is reserved by the launcher release and cannot be installed "
                + "from a registry.");
        }
        if (BundledModulePath(id) is { } bundled)
        {
            throw Refusal(
                ModuleErrorCodes.Bundled,
                $"Module '{id}' is bundled with the launcher at '{bundled}'; install a launcher "
                + "update instead of replacing a bundled module.");
        }

        if (request.Action is not (ModulePackageAction.Install or ModulePackageAction.SwitchVersion))
            return await PlanMaintenanceAsync(request, ct).ConfigureAwait(false);
        var version = NormalizeOptional(request.Version);
        var range = NormalizeOptional(request.Range);
        var effectiveRange = version ?? range ?? "*";
        if (version is not null)
        {
            if (!ModuleVersion.TryParse(version, out var parsedVersion, out var versionError))
            {
                throw InvalidRequest(
                    $"Module version '{version}' is not a valid semantic version: {versionError}");
            }
            if (range is not null)
            {
                if (!ModuleVersionRange.TryParse(range, out var requestedRange, out var rangeError))
                    throw InvalidRequest($"Module range '{range}' is invalid: {rangeError}");
                if (!requestedRange!.Contains(parsedVersion))
                {
                    throw InvalidRequest(
                        $"Module range '{range}' does not include requested version '{version}'.");
                }
            }
        }
        else if (range is not null
                 && !ModuleVersionRange.TryParse(range, out _, out var invalidRange))
        {
            throw InvalidRequest($"Module range '{range}' is invalid: {invalidRange}");
        }

        var loader = new ModuleRegistryLoader(_deployment, _services);
        var load = await loader.LoadAsync(null, refresh: false, ct).ConfigureAwait(false);
        if (load.Registry is null)
        {
            throw new ApiException(new ApiError(
                ModuleErrorCodes.RegistryUnavailable,
                "The module registry could not be loaded.",
                ReasonDetails(load.Error)));
        }
        var registry = load.Registry;
        if (!registry.Signed)
        {
            throw Refusal(
                ModuleErrorCodes.RegistryUnsigned,
                "The configured module registry is unsigned; typed module install accepts a "
                + "signed registry only.");
        }

        var offers = (registry.Document.Modules ?? [])
            .Where(entry => string.Equals(entry.Id, id, StringComparison.Ordinal))
            .ToArray();
        if (offers.Length == 0)
        {
            throw Refusal(
                ModuleErrorCodes.OfferNotFound,
                $"The signed registry has no offer for module '{id}'.");
        }
        if (!ModuleVersionRange.TryParse(effectiveRange, out var rootRange, out var rootRangeError))
            throw InvalidRequest($"Module range '{effectiveRange}' is invalid: {rootRangeError}");
        var matching = offers
            .Where(entry => ModuleVersion.TryParse(entry.Version, out var candidate, out _)
                && rootRange!.Contains(candidate))
            .ToArray();
        if (matching.Length == 0)
        {
            throw Refusal(
                ModuleErrorCodes.OfferNotFound,
                $"The signed registry has no offer for module '{id}' matching '{effectiveRange}'.");
        }
        var compatible = matching
            .Where(entry => ModulePlatforms.Supports(entry.Platforms))
            .ToArray();
        if (compatible.Length == 0)
        {
            var targeted = string.Join(
                "; ",
                matching.Select(entry => ModulePlatforms.Display(entry.Platforms))
                    .Distinct(StringComparer.Ordinal));
            throw Refusal(
                ModuleErrorCodes.PlatformUnsupported,
                $"The signed registry offers for module '{id}' matching '{effectiveRange}' target "
                + $"{targeted}; this host is {ModulePlatforms.Current}.");
        }

        var packages = new ModulePackageState(_deployment);
        var installed = packages.Versions();
        if (request.Action == ModulePackageAction.SwitchVersion && !packages.Managed.ContainsKey(id))
            throw Refusal(ModuleErrorCodes.NotFound, $"'{id}' is not a user-installed package.");
        var provided = new Dictionary<string, string>(installed, StringComparer.Ordinal);
        provided.Remove(id);
        var resolution = registry.Resolve(id, effectiveRange, optionalIds: null, provided, out var resolveError);
        if (resolution is null)
        {
            throw Refusal(
                ModuleErrorCodes.Incompatible,
                resolveError ?? $"Module '{id}' could not be resolved from the signed registry.");
        }
        var rootSelection = resolution.Packages.FirstOrDefault(selection =>
            string.Equals(selection.Id, id, StringComparison.Ordinal))
            ?? throw Refusal(
                ModuleErrorCodes.OfferNotFound,
                $"The signed registry resolution did not select module '{id}'.");
        if (rootSelection.Entry.Kind is not (ModuleKinds.Game or ModuleKinds.Extension))
        {
            throw Refusal(
                ModuleErrorCodes.UnsupportedKind,
                $"Registry offer '{id}' {rootSelection.Version} has unsupported kind "
                + $"'{rootSelection.Entry.Kind}'; typed module install accepts game and extension modules.");
        }
        if (!registry.IsSigned(rootSelection.Entry))
        {
            throw Refusal(
                ModuleErrorCodes.RegistryUnsigned,
                $"Registry offer for '{id}' {rootSelection.Version} is not from a signed registry source.");
        }
        if (version is not null && rootSelection.Version != version)
            throw Refusal(ModuleErrorCodes.OfferNotFound, $"The registry did not resolve the exact version '{version}'.");
        if (packages.ValidateResolution(resolution) is { } conflict)
            throw Refusal(ModuleErrorCodes.Incompatible, conflict);
        foreach (var selection in resolution.Packages)
        {
            if (request.Action == ModulePackageAction.SwitchVersion && selection.Id == id
                || !installed.TryGetValue(selection.Id, out var installedVersion)
                || !ModuleVersion.TryParse(installedVersion, out var current, out _)
                || !ModuleVersion.TryParse(selection.Version, out var selected, out _)
                || selected.CompareTo(current) >= 0)
            {
                continue;
            }
            throw Refusal(
                ModuleErrorCodes.Downgrade,
                $"Module '{selection.Id}' {installedVersion} is installed; refusing to downgrade it "
                + $"to {selection.Version}.");
        }

        var authority = await ResolveOfficialAuthorityAsync(ct).ConfigureAwait(false);
        var effectiveManagement = new ModuleManagementOperations(
            _deployment with { OfficialAddons = authority },
            _services);
        var feed = await effectiveManagement.LoadRevocationFeedForApiAsync(ct).ConfigureAwait(false);
        if (feed.Error is not null)
        {
            throw Refusal(
                ModuleErrorCodes.RevocationUnavailable,
                $"The signed module revocation feed could not be verified: {ApiRedaction.RedactText(feed.Error)}");
        }
        foreach (var selection in resolution.Packages)
        {
            if (feed.List?.Match(selection.Id, selection.Version, null) is { } revoked)
            {
                throw Refusal(
                    ModuleErrorCodes.Revoked,
                    $"Module '{selection.Id}' {selection.Version} {revoked}.");
            }
        }

        var officialEntries = new Dictionary<string, OfficialAddonInventoryEntry>(
            StringComparer.Ordinal);
        var selections = new List<ModuleInstallSelection>();
        foreach (var selection in resolution.Packages
                     .OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            if (!registry.IsSigned(selection.Entry))
            {
                throw Refusal(
                    ModuleErrorCodes.RegistryUnsigned,
                    $"Registry offer for '{selection.Id}' {selection.Version} is not from a signed "
                    + "registry source.");
            }
            if (selection.Entry.Kind is not (ModuleKinds.Game or ModuleKinds.Extension))
            {
                throw Refusal(
                    ModuleErrorCodes.UnsupportedKind,
                    $"Registry offer '{selection.Id}' {selection.Version} has unsupported kind "
                    + $"'{selection.Entry.Kind}'; typed module install accepts game and extension "
                    + "modules.");
            }
            var officialEntry = authority.FindEntry(selection.Id);
            var selectionOfficial = officialEntry is not null;
            if (selectionOfficial)
            {
                if (!string.Equals(
                        officialEntry!.Role,
                        OfficialAddonInventoryEntry.OfficialAddonRole,
                        StringComparison.Ordinal))
                {
                    throw Refusal(
                        ModuleErrorCodes.OfficialNotApproved,
                        $"Official add-on '{selection.Id}' inventory role '{officialEntry.Role}' is "
                        + "not an approved executable official add-on.");
                }
                if (!string.Equals(
                        officialEntry.Version,
                        selection.Version,
                        StringComparison.Ordinal))
                {
                    throw Refusal(
                        ModuleErrorCodes.OfficialVersionUnmatched,
                        $"Official add-on '{selection.Id}' offer version '{selection.Version}' does "
                        + $"not match the approved inventory version '{officialEntry.Version}'.");
                }
                officialEntries[selection.Id] = officialEntry;
            }
            else if (ModuleManagementOperations.HasOfficialAddonHistory(_deployment.Root, selection.Id)
                     || IsWithinOfficialNamespace(authority, selection.Id))
            {
                throw Refusal(
                    ModuleErrorCodes.OfficialNotApproved,
                    $"Official add-on '{selection.Id}' is not approved by the current verified "
                    + "official add-on inventory; refusing the install.");
            }
            var installedSame = installed.TryGetValue(selection.Id, out var selectionInstalled)
                && string.Equals(selectionInstalled, selection.Version, StringComparison.Ordinal);
            selections.Add(new ModuleInstallSelection(
                selection.Id,
                selection.Version,
                selection.Entry.Package.Sha256,
                selectionOfficial,
                ActivateInProcess: !installedSame || !_catalog.Descriptors.Any(item => item.Id == selection.Id)));
        }

        var official = officialEntries.ContainsKey(id);
        var installedVersionFound = installed.TryGetValue(id, out var currentInstalled)
            ? currentInstalled
            : null;
        var alreadyInstalled = installedVersionFound is not null
            && string.Equals(
                installedVersionFound,
                rootSelection.Version,
                StringComparison.Ordinal)
            && selections.All(selection =>
                installed.TryGetValue(selection.ModuleId, out var selectionInstalled)
                && string.Equals(selectionInstalled, selection.Version, StringComparison.Ordinal));
        // Registry loading and the official-inventory authority check may fetch and cache signed
        // bytes (including a missing/stale official inventory refresh) for every plan, including an
        // already-installed one, so both effects are always part of the reviewed grant.
        var requiresNetwork = true;
        var requiresWrite = true;
        var requiresActivation = selections.Any(selection => selection.ActivateInProcess);

        var warnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(load.Warning))
            warnings.Add(ApiRedaction.RedactText(load.Warning!));
        if (!string.IsNullOrWhiteSpace(feed.Warning))
            warnings.Add(ApiRedaction.RedactText(feed.Warning!));
        if (resolution.Stale)
            warnings.Add("The signed registry is accepted within its configured offline grace window.");
        var diagnostics = new List<ApiDiagnostic>();
        if (alreadyInstalled)
        {
            diagnostics.Add(new ApiDiagnostic(
                "module.install.already-installed",
                ApiSeverity.Info,
                $"Module '{id}' {rootSelection.Version} is already installed.",
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = id,
                    ["version"] = rootSelection.Version,
                }));
        }
        var packageIdentity = string.Join(
            ";",
            selections.Select(selection =>
            {
                var approved = officialEntries.TryGetValue(selection.ModuleId, out var entry)
                    ? entry
                    : null;
                return string.Join(
                    "|",
                    selection.ModuleId,
                    selection.Version,
                    selection.PackageSha256,
                    approved?.PackageDigest ?? string.Empty,
                    approved?.DescriptorDigest ?? string.Empty,
                    approved?.TreeDigest ?? string.Empty,
                    selection.ActivateInProcess ? "activate" : "inert");
            }));
        var fingerprint = EffectPlanner.Fingerprint(
            "module.install.observation",
            id,
            rootSelection.Version,
            rootSelection.Entry.Package.Sha256,
            packageIdentity,
            official ? "official" : "third-party",
            officialEntries.Count > 0
                ? authority.Inventory.Generation.ToString(CultureInfo.InvariantCulture)
                : string.Empty,
            installedVersionFound ?? string.Empty,
            alreadyInstalled ? "present" : "absent");
        var observation = new ModuleInstallObservation(
            id,
            rootSelection.Version,
            rootSelection.Entry.Package.Sha256,
            official,
            alreadyInstalled,
            installedVersionFound,
            requiresNetwork,
            requiresWrite,
            requiresActivation,
            fingerprint,
            diagnostics,
            warnings)
        {
            Selections = selections.ToArray(),
        };
        return new PlannedInstall(
            observation,
            effectiveRange,
            authority,
            official,
            alreadyInstalled,
            installedVersionFound,
            warnings);
    }

    private async Task<OfficialAddonAuthority> ResolveOfficialAuthorityAsync(CancellationToken ct)
    {
        var state = _runtime.LoadOfficialAddons(
            _deployment.TrustPolicy,
            _time.GetUtcNow(),
            _runtime.StartupEnrollment,
            _runtime.RevocationGate);
        if (state.Authority is not null)
            return state.Authority;

        OfficialAddonRefreshResult refreshed;
        try
        {
            refreshed = await _runtime.RefreshOfficialAddonsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw OfficialUnavailable(
                "The official add-on inventory is missing or stale and its refresh failed: "
                + ApiRedaction.RedactText(exception.Message),
                exception.Message);
        }
        if (!refreshed.Success)
        {
            var reason = refreshed.Error
                ?? "the official add-on refresh service returned no inventory.";
            throw OfficialUnavailable(
                "The official add-on inventory is missing or stale and its refresh failed: "
                + ApiRedaction.RedactText(reason),
                reason);
        }
        state = _runtime.LoadOfficialAddons(
            _deployment.TrustPolicy,
            _time.GetUtcNow(),
            _runtime.StartupEnrollment,
            _runtime.RevocationGate);
        if (state.Authority is null)
        {
            var reason = state.Error
                ?? state.Warning
                ?? "the refreshed official add-on inventory could not be admitted.";
            throw OfficialUnavailable(
                "The official add-on inventory could not be admitted after refresh: "
                + ApiRedaction.RedactText(reason),
                reason);
        }
        return state.Authority;
    }

    private ModuleInstallExecution ReloadFailure(
        PlannedInstall planned,
        bool installed,
        bool changed,
        IReadOnlyList<string> warnings,
        Exception exception, bool local = false)
    {
        var reason = ApiRedaction.RedactText(exception.Message);
        var expectsActivation = local || (planned.Observation.Selections.Count > 0
            ? planned.Observation.Selections.Any(selection => selection.ActivateInProcess)
            : planned.OfficialAddon);
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["moduleId"] = planned.Observation.ModuleId,
            ["version"] = planned.Observation.ResolvedVersion,
            ["installed"] = installed ? "true" : "false",
            ["changed"] = changed ? "true" : "false",
            ["activated"] = "false",
            ["restartRequired"] = expectsActivation ? "true" : "false",
            ["reason"] = reason,
        };
        var diagnostic = new ApiDiagnostic(
            ModuleErrorCodes.ReloadFailed,
            ApiSeverity.Error,
            "The module change was saved but the running catalog could not be updated. Restart Rook.",
            Details: details);
        var outcome = new ModuleInstallOutcome(
            planned.Observation.ModuleId,
            planned.Observation.ResolvedVersion,
            planned.InstalledVersion,
            Installed: installed,
            Changed: changed,
            Activated: false,
            RestartRequired: expectsActivation,
            OfficialAddon: planned.OfficialAddon,
            CatalogGeneration: CurrentCatalogGeneration(),
            ReloadDiagnostics: [diagnostic],
            Warnings: warnings);
        return new ModuleInstallExecution(
            outcome,
            new ApiError(ModuleErrorCodes.ReloadFailed, diagnostic.Message, details, [diagnostic]));
    }

    private string CurrentCatalogGeneration()
    {
        try
        {
            var current = _currentCatalogGeneration();
            return string.IsNullOrWhiteSpace(current) ? _catalog.Generation : current;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return _catalog.Generation;
        }
    }

    private string? BundledModulePath(string id)
    {
        foreach (var root in _deployment.BundledRoots ?? [])
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            var candidate = Path.Combine(root, id);
            if (Directory.Exists(candidate) || File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static bool IsWithinOfficialNamespace(OfficialAddonAuthority authority, string id) =>
        authority.OfficialDomains.Any(domain => domain.Namespaces.Any(@namespace =>
            OfficialAddonRules.IsWithinNamespace(id, @namespace)));

    private static bool IsActivated(
        ModuleInstallReloadObservation reload,
        string moduleId,
        string expectedVersion)
    {
        var observed = reload.Find(moduleId);
        return observed is not null
            && string.Equals(observed.Version, expectedVersion, StringComparison.Ordinal)
            && observed.Healthy;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IReadOnlyList<string> MergeWarnings(
        IReadOnlyList<string> first,
        IReadOnlyList<string>? second)
    {
        var merged = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var warning in first.Concat(second ?? []))
        {
            if (string.IsNullOrWhiteSpace(warning))
                continue;
            var redacted = ApiRedaction.RedactText(warning);
            if (seen.Add(redacted))
                merged.Add(redacted);
        }
        return merged;
    }

    private static IReadOnlyList<string> MergeWarnings(List<string> first, List<string>? second) =>
        MergeWarnings((IReadOnlyList<string>)first, second);

    private static Dictionary<string, string>? ReasonDetails(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return null;
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["reason"] = ApiRedaction.RedactText(reason),
        };
    }

    private static ApiException InvalidRequest(string message) =>
        new(new ApiError(ApiErrorCodes.ArgumentInvalid, message));

    private static ApiException Refusal(string code, string message) =>
        new(new ApiError(code, message));

    private static ApiException OfficialUnavailable(string message, string? reason)
    {
        var details = ReasonDetails(reason) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var diagnostic = new ApiDiagnostic(
            ModuleErrorCodes.OfficialInventoryUnavailable,
            ApiSeverity.Error,
            message,
            Hint: "Configure the signed official add-on inventory source and refresh it, then retry the install.",
            Details: details,
            Actions: [new NextAction("module.official-refresh")]);
        return new ApiException(new ApiError(
            ModuleErrorCodes.OfficialInventoryUnavailable,
            message,
            details,
            [diagnostic]));
    }

    private static ApiException MapInstallFailure(
        ProductCommandResult result,
        ModuleInstallObservation observation)
    {
        var message = ApiRedaction.RedactText(FailureText(result));
        var code = result.Error?.Code is { Length: > 0 } explicitCode
            && !string.Equals(explicitCode, "command.failed", StringComparison.Ordinal)
                ? explicitCode
                : ClassifyFailure(message);
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["moduleId"] = observation.ModuleId,
            ["version"] = observation.ResolvedVersion,
        };
        if (result.Error?.Details is { } extra)
        {
            foreach (var pair in extra)
                details[pair.Key] = ApiRedaction.RedactText(pair.Value);
        }
        return new ApiException(new ApiError(code, message, details));
    }

    private static string FailureText(ProductCommandResult result) =>
        result.Error?.Message
        ?? result.Fields.FirstOrDefault(field =>
            field.Label is "Error" or "Reason" or "Refusal").Value
        ?? "The module install failed.";

    private static string ClassifyFailure(string message)
    {
        if (message.Contains("re-plan and re-consent", StringComparison.OrdinalIgnoreCase)
            || message.Contains("changed while the install was planned", StringComparison.OrdinalIgnoreCase)
            || message.Contains("installed module set changed", StringComparison.OrdinalIgnoreCase))
        {
            return ApiErrorCodes.ConsentPlanMismatch;
        }
        if (message.Contains("not signed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("unsigned", StringComparison.OrdinalIgnoreCase)
            || message.Contains("signature", StringComparison.OrdinalIgnoreCase))
        {
            return ModuleErrorCodes.PackageUnsigned;
        }
        if (message.Contains("revoked", StringComparison.OrdinalIgnoreCase))
            return ModuleErrorCodes.Revoked;
        if (message.Contains("sha256", StringComparison.OrdinalIgnoreCase)
            || message.Contains("digest", StringComparison.OrdinalIgnoreCase))
        {
            return ModuleErrorCodes.PackageTampered;
        }
        if (message.Contains("not approved", StringComparison.OrdinalIgnoreCase)
            && message.Contains("official", StringComparison.OrdinalIgnoreCase))
        {
            return ModuleErrorCodes.OfficialNotApproved;
        }
        if (message.Contains("does not match the verified official add-on inventory", StringComparison.OrdinalIgnoreCase)
            || message.Contains("post-validation trust audit", StringComparison.OrdinalIgnoreCase))
        {
            return ModuleErrorCodes.OfficialPackageRejected;
        }
        if (message.Contains("platform", StringComparison.OrdinalIgnoreCase)
            || message.Contains("this host is", StringComparison.OrdinalIgnoreCase))
        {
            return ModuleErrorCodes.PlatformUnsupported;
        }
        if (message.Contains("older", StringComparison.OrdinalIgnoreCase)
            || message.Contains("downgrade", StringComparison.OrdinalIgnoreCase))
        {
            return ModuleErrorCodes.Downgrade;
        }
        if (message.Contains("bundled", StringComparison.OrdinalIgnoreCase))
            return ModuleErrorCodes.Bundled;
        if (message.Contains("reserved", StringComparison.OrdinalIgnoreCase))
            return ModuleErrorCodes.ReservedId;
        if (message.Contains("revocation", StringComparison.OrdinalIgnoreCase))
            return ModuleErrorCodes.RevocationUnavailable;
        if (message.Contains("registry could not be loaded", StringComparison.OrdinalIgnoreCase))
            return ModuleErrorCodes.RegistryUnavailable;
        return ModuleErrorCodes.InstallFailed;
    }

    private sealed record PlannedInstall(
        ModuleInstallObservation Observation,
        string EffectiveRange,
        OfficialAddonAuthority? Authority,
        bool OfficialAddon,
        bool AlreadyInstalled,
        string? InstalledVersion,
        List<string> Warnings);
}
