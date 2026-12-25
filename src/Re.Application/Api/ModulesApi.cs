using Re.Product;
using ApiEffect = Re.Product.Api.Effect;
using Re.Product.Api;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    /// <inheritdoc />
    public Task<ModulesPage> QueryModulesAsync(
        ModulesQuery? query = null,
        CancellationToken ct = default)
    {
        var request = query ?? new ModulesQuery();
        return GuardAsync(async token =>
        {
            var source = Require(_deps.Modules, "modules");
            var observation = await source
                .ReadModulesAsync(request.IncludeHealth, token)
                .ConfigureAwait(false);
            var state = Snapshot();
            var items = observation.Modules
                .Select(module => module.DesktopView is null
                    ? module
                    : module with { DesktopView = null })
                .ToArray();
            var page = ApiPaging.Slice(
                items,
                request.Page,
                EffectPlanner.Fingerprint(
                    "modules", request.IncludeHealth ? "health" : "status"),
                state);
            return new ModulesPage(
                page.Items,
                page.NextCursor,
                page.Generation,
                page.StateRevision,
                page.DaemonEpoch,
                observation.TrustMode,
                observation.Root,
                observation.BundledRoots,
                observation.Audit,
                observation.Warnings,
                observation.DuplicateIds,
                observation.HealthAvailable,
                observation.ObservedAt);
        }, ct);
    }

    /// <inheritdoc />
    public Task<ApplicationInstallTriggerSnapshot> QueryApplicationInstallTriggersAsync(
        bool refresh = false,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return GuardAsync(token =>
        {
            var source = Require(_deps.ApplicationTriggers, "application-triggers");
            var observed = source.Observe(refresh, token);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(CanonicalizeTriggerSnapshot(observed));
        }, ct);
    }

    /// <inheritdoc />
    public Task<ModuleDetail> GetModuleAsync(
        string moduleId,
        CancellationToken ct = default)
    {
        var id = RequireText(moduleId, nameof(moduleId));
        return GuardAsync(async token =>
        {
            var source = Require(_deps.Modules, "modules");
            var observation = await source
                .ReadModulesAsync(includeHealth: true, token)
                .ConfigureAwait(false);
            if (observation.DuplicateIds.Contains(id, StringComparer.Ordinal))
            {
                throw new ApiException(new ApiError(
                    ModuleErrorCodes.DuplicateId,
                    $"Module '{id}' is installed in more than one root."));
            }
            var matches = observation.Modules
                .Where(module => string.Equals(module.Id, id, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length == 0)
            {
                throw new ApiException(new ApiError(
                    ModuleErrorCodes.NotFound,
                    $"No installed module has id '{id}'."));
            }
            if (matches.Length > 1)
            {
                throw new ApiException(new ApiError(
                    ModuleErrorCodes.DuplicateId,
                    $"Module '{id}' is installed in more than one root."));
            }
            var state = Snapshot();
            return new ModuleDetail(
                matches[0],
                observation.TrustMode,
                observation.Audit,
                observation.Warnings,
                observation.HealthAvailable,
                state.CatalogGeneration,
                state.Revision)
            {
                DaemonEpoch = state.DaemonEpoch,
            };
        }, ct);
    }

    /// <inheritdoc />
    public Task<ModuleInstallPlanView> PlanModuleInstallAsync(
        ModuleInstallRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return GuardAsync(async token =>
        {
            var (view, _) = await PlanModuleInstallCoreAsync(request, Snapshot(), token)
                .ConfigureAwait(false);
            return view;
        }, ct);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ModuleInstallOutcome>> InstallModuleAsync(
        ModuleInstallRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalized = NormalizeInstallRequest(request);
        var source = RequireModuleMutationSource();
        ModuleInstallPlanView preflight = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            (preflight, _) = await PlanModuleInstallCoreAsync(normalized, preflightState, token)
                .ConfigureAwait(false);
            EffectPlanner.RequirePlan(preflight, consent);
            return true;
        }, ct).ConfigureAwait(false);

        var (operation, title) = PackageOperation(normalized);
        var input = PackageInput(operation, normalized);
        var fingerprint = EffectPlanner.RequestFingerprint(
            operation, input, preflightState, preflight.PlanHash, consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            title,
            operation,
            async (context, token) =>
            {
                ModuleInstallObservation observation = null!;
                await _planner.ExclusiveAsync(async locked =>
                {
                    var (plan, observed) = await PlanModuleInstallCoreAsync(
                            normalized, Snapshot(), locked)
                        .ConfigureAwait(false);
                    EffectPlanner.RequirePlan(plan, consent);
                    observation = observed;
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var execution = await source.InstallAsync(normalized, observation, async (module, lines, promptToken) =>
                    {
                        var answer = await context.PromptAsync(new OperationPrompt(
                            string.Empty, PromptKind.Confirm, $"Allow access for {module}?",
                            Lines: lines, DefaultConfirmed: false) { IsModuleAccess = true }, promptToken).ConfigureAwait(false);
                        return answer.Confirmed == true;
                    }, inner)
                        .ConfigureAwait(false);
                    var outcome = execution.Outcome with { Action = normalized.Action };
                    if (execution.Error is not null)
                    {
                        var error = ApiRedaction.Redact(execution.Error);
                        var diagnostics = error.Diagnostics ?? outcome.ReloadDiagnostics;
                        return OperationRunResult<ModuleInstallOutcome>.Failure(
                            error, outcome, diagnostics);
                    }
                    return OperationRunResult<ModuleInstallOutcome>.Success(outcome);
                }, token).ConfigureAwait(false);
            },
            moduleId: normalized.ModuleId);
    }

    private async Task<(ModuleInstallPlanView View, ModuleInstallObservation Observation)>
        PlanModuleInstallCoreAsync(
            ModuleInstallRequest request,
            StateSnapshot state,
            CancellationToken ct)
    {
        var source = RequireModuleMutationSource();
        var normalized = NormalizeInstallRequest(request);
        var observation = await source.PlanInstallAsync(normalized, ct).ConfigureAwait(false);
        if (!string.Equals(observation.ModuleId, normalized.ModuleId, StringComparison.Ordinal))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.Failed,
                "The module mutation source returned an observation for another module."));
        }
        var effects = new List<ApiEffect>();
        if (observation.RequiresNetwork)
        {
            effects.Add(new ApiEffect(
                EffectKind.Network, $"module:{observation.ModuleId}/registry"));
        }
        if (observation.RequiresWrite)
        {
            effects.Add(new ApiEffect(
                EffectKind.Write, $"module:{observation.ModuleId}/store"));
        }
        if (normalized.Action == ModulePackageAction.Remove)
            effects.Add(new ApiEffect(EffectKind.Delete, $"module:{observation.ModuleId}/package"));
        var activationScopes = observation.Selections
            .Where(selection => selection.ActivateInProcess)
            .Select(selection => selection.ModuleId)
            .Where(moduleId => !string.IsNullOrWhiteSpace(moduleId))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(moduleId => moduleId, StringComparer.Ordinal)
            .ToArray();
        if (activationScopes.Length == 0 && observation.RequiresActivation)
            activationScopes = [observation.ModuleId];
        foreach (var activationId in activationScopes)
        {
            effects.Add(new ApiEffect(
                EffectKind.Execute, $"module:{activationId}/activation"));
        }
        var required = effects
            .Select(effect => effect.Kind)
            .Where(kind => kind != EffectKind.Read)
            .Distinct()
            .OrderBy(kind => kind)
            .ToArray();
        var (operation, _) = PackageOperation(normalized);
        var input = PackageInput(operation, normalized);
        var payload = EffectPlanner.Fingerprint(observation.Fingerprint);
        var plan = EffectPlanner.Plan(
            operation,
            input,
            payload,
            true,
            effects,
            required,
            observation.Diagnostics,
            state);
        var warnings = observation.Warnings.Select(ApiRedaction.RedactText).ToArray();
        var view = new ModuleInstallPlanView(
            plan.PlanId,
            plan.PlanHash,
            plan.CanApply,
            plan.Effects,
            plan.RequiredGrants,
            plan.Diagnostics,
            observation.ModuleId,
            observation.ResolvedVersion,
            observation.PackageSha256,
            observation.OfficialAddon,
            observation.AlreadyInstalled,
            observation.InstalledVersion,
            warnings) { Action = normalized.Action };
        return (view, observation);
    }

    /// <inheritdoc />
    public Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedGrantAsync(
        string moduleId,
        CancellationToken ct = default)
    {
        var id = RequireText(moduleId, nameof(moduleId));
        return GuardAsync(async token =>
        {
            var source = RequireUnsandboxedSource();
            var observation = await source.PlanGrantAsync(id, token).ConfigureAwait(false);
            return BuildUnsandboxedPlan(observation, Snapshot());
        }, ct);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ModuleUnsandboxedOutcome>> GrantModuleUnsandboxedAsync(
        string moduleId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var id = RequireText(moduleId, nameof(moduleId));
        var source = RequireUnsandboxedSource();
        ModuleUnsandboxedPlanView preflight = null!;
        ModuleUnsandboxedObservation preflightObservation = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflightObservation = await source.PlanGrantAsync(id, token).ConfigureAwait(false);
            preflight = BuildUnsandboxedPlan(preflightObservation, preflightState);
            RequireUnsandboxedPlan(preflight, preflightObservation, consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint("module.unsandboxed.grant", id);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "module.unsandboxed.grant", input, preflightState, preflight.PlanHash, consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Grant unsandboxed execution to module {id}",
            "module.unsandboxed.grant",
            async (context, token) =>
            {
                ModuleUnsandboxedObservation observation = null!;
                await _planner.ExclusiveAsync(async locked =>
                {
                    observation = await source.PlanGrantAsync(id, locked).ConfigureAwait(false);
                    var plan = BuildUnsandboxedPlan(observation, Snapshot());
                    RequireUnsandboxedPlan(plan, observation, consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var execution = await source.GrantAsync(id, observation, inner)
                        .ConfigureAwait(false);
                    if (execution.Error is not null)
                    {
                        var error = ApiRedaction.Redact(execution.Error);
                        var diagnostics = error.Diagnostics ?? execution.Outcome.ReloadDiagnostics;
                        return OperationRunResult<ModuleUnsandboxedOutcome>.Failure(
                            error, execution.Outcome, diagnostics);
                    }
                    return OperationRunResult<ModuleUnsandboxedOutcome>.Success(execution.Outcome);
                }, token).ConfigureAwait(false);
            },
            moduleId: id).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedRevokeAsync(
        string moduleId,
        CancellationToken ct = default)
    {
        var id = RequireText(moduleId, nameof(moduleId));
        return GuardAsync(async token =>
        {
            var source = RequireUnsandboxedSource();
            var observation = await source.PlanRevokeAsync(id, token).ConfigureAwait(false);
            return BuildUnsandboxedPlan(observation, Snapshot());
        }, ct);
    }

    /// <inheritdoc />
    public async Task<OperationHandle<ModuleUnsandboxedOutcome>> RevokeModuleUnsandboxedAsync(
        string moduleId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var id = RequireText(moduleId, nameof(moduleId));
        var source = RequireUnsandboxedSource();
        ModuleUnsandboxedPlanView preflight = null!;
        ModuleUnsandboxedObservation preflightObservation = null!;
        StateSnapshot preflightState = default!;
        await _planner.ExclusiveAsync(async token =>
        {
            preflightState = Snapshot();
            preflightObservation = await source.PlanRevokeAsync(id, token).ConfigureAwait(false);
            preflight = BuildUnsandboxedPlan(preflightObservation, preflightState);
            RequireUnsandboxedPlan(preflight, preflightObservation, consent);
            return true;
        }, ct).ConfigureAwait(false);

        var input = EffectPlanner.Fingerprint("module.unsandboxed.revoke", id);
        var fingerprint = EffectPlanner.RequestFingerprint(
            "module.unsandboxed.revoke", input, preflightState, preflight.PlanHash, consent?.Granted);
        return await _operations.StartAsync(
            OperationIds.ResolveIdempotencyKey(idempotencyKey),
            fingerprint,
            $"Revoke unsandboxed execution for module {id}",
            "module.unsandboxed.revoke",
            async (context, token) =>
            {
                ModuleUnsandboxedObservation observation = null!;
                await _planner.ExclusiveAsync(async locked =>
                {
                    observation = await source.PlanRevokeAsync(id, locked).ConfigureAwait(false);
                    var plan = BuildUnsandboxedPlan(observation, Snapshot());
                    RequireUnsandboxedPlan(plan, observation, consent);
                    return true;
                }, token).ConfigureAwait(false);
                return await RunOperationAsync(async inner =>
                {
                    var execution = await source.RevokeAsync(id, observation, inner)
                        .ConfigureAwait(false);
                    if (execution.Error is not null)
                    {
                        var error = ApiRedaction.Redact(execution.Error);
                        var diagnostics = error.Diagnostics ?? execution.Outcome.ReloadDiagnostics;
                        return OperationRunResult<ModuleUnsandboxedOutcome>.Failure(
                            error, execution.Outcome, diagnostics);
                    }
                    return OperationRunResult<ModuleUnsandboxedOutcome>.Success(execution.Outcome);
                }, token).ConfigureAwait(false);
            },
            moduleId: id).ConfigureAwait(false);
    }

    private IModuleUnsandboxedGrantSource RequireUnsandboxedSource()
    {
        var source = _deps.UnsandboxedGrants;
        if (source is null)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "Per-module unsandboxed grants are not wired into this runtime.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["capability"] = "modules",
                }));
        }
        AuthorizeDependency(source, "module.unsandboxed");
        return source;
    }

    private static ModuleUnsandboxedPlanView BuildUnsandboxedPlan(
        ModuleUnsandboxedObservation observation,
        StateSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(observation);
        var id = RequireText(observation.ModuleId, nameof(observation.ModuleId));
        var revoke = string.Equals(observation.Action, "revoke", StringComparison.Ordinal);
        var effects = new List<ApiEffect>
        {
            new(EffectKind.Write, $"module:{id}/unsandboxed-grant"),
            new(EffectKind.Execute, $"module:{id}/activation"),
        };
        var required = effects
            .Select(effect => effect.Kind)
            .Distinct()
            .OrderBy(kind => kind)
            .ToArray();
        var input = EffectPlanner.Fingerprint(
            revoke ? "module.unsandboxed.revoke" : "module.unsandboxed.grant",
            id);
        var payload = EffectPlanner.Fingerprint(
            observation.Action,
            observation.Fingerprint,
            observation.CanApply ? "1" : "0");
        var plan = EffectPlanner.Plan(
            revoke ? "module.unsandboxed.revoke" : "module.unsandboxed.grant",
            input,
            payload,
            observation.CanApply,
            effects,
            required,
            observation.Diagnostics,
            state);
        return new ModuleUnsandboxedPlanView(
            plan.PlanId,
            plan.PlanHash,
            plan.CanApply,
            plan.Effects,
            plan.RequiredGrants,
            plan.Diagnostics,
            observation.Action,
            observation.ModuleId,
            observation.Version,
            observation.CanonicalDescriptorDigest,
            observation.TreeDigest,
            observation.PackageSha256,
            observation.Assembly,
            observation.Verification,
            observation.SignerId,
            observation.SignerSha256,
            observation.PlatformRid,
            observation.ProfileScope,
            observation.PlacementPolicy,
            observation.Role,
            observation.Placement,
            observation.GrantState,
            observation.GrantId,
            observation.GrantExpiresAt,
            observation.RefusalCode,
            observation.RefusalMessage,
            observation.Risks.Select(ApiRedaction.RedactText).ToArray(),
            observation.Warnings.Select(ApiRedaction.RedactText).ToArray());
    }

    private static void RequireUnsandboxedPlan(
        ModuleUnsandboxedPlanView plan,
        ModuleUnsandboxedObservation observation,
        ConsentGrant? consent)
    {
        try
        {
            EffectPlanner.RequirePlan(plan, consent);
        }
        catch (ApiException exception) when (
            exception.Error.Code == ApiErrorCodes.PlanNotApplicable
            && !string.IsNullOrWhiteSpace(observation.RefusalCode))
        {
            var code = observation.RefusalCode!;
            var message = string.IsNullOrWhiteSpace(observation.RefusalMessage)
                ? exception.Error.Message
                : ApiRedaction.RedactText(observation.RefusalMessage!);
            throw new ApiException(new ApiError(
                code,
                message,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = observation.ModuleId,
                    ["planId"] = plan.PlanId,
                    ["planHash"] = plan.PlanHash,
                },
                plan.Diagnostics));
        }
    }

    private IModuleMutationSource RequireModuleMutationSource()
    {
        var source = _deps.ModuleMutations;
        if (source is null)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "Typed module installation is not wired into this runtime.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["capability"] = "modules",
                }));
        }
        AuthorizeDependency(source, "module.install");
        return source;
    }

    private static (string Operation, string Title) PackageOperation(ModuleInstallRequest request) =>
        request.Action switch
        {
            ModulePackageAction.Install => ("module.install", $"Install module {request.ModuleId}"),
            ModulePackageAction.SwitchVersion => ("module.switch-version", $"Switch {request.ModuleId} to {request.Version}"),
            ModulePackageAction.Enable => ("module.enable", $"Enable {request.ModuleId}"),
            ModulePackageAction.Disable => ("module.disable", $"Disable {request.ModuleId}"),
            ModulePackageAction.Remove => ("module.remove", $"Remove {request.ModuleId}"),
            ModulePackageAction.Rollback => ("module.rollback", $"Roll back {request.ModuleId}"),
            _ => throw new ApiException(new ApiError(ApiErrorCodes.ArgumentInvalid, "Unknown module action.")),
        };

    private static string PackageInput(string operation, ModuleInstallRequest request) =>
        EffectPlanner.Fingerprint(operation, request.ModuleId, request.Version ?? string.Empty, request.Range ?? string.Empty);

    private static ModuleInstallRequest NormalizeInstallRequest(ModuleInstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var moduleId = RequireText(request.ModuleId, nameof(request.ModuleId));
        var version = string.IsNullOrWhiteSpace(request.Version) ? null : request.Version.Trim();
        var range = string.IsNullOrWhiteSpace(request.Range) ? null : request.Range.Trim();
        if (!Enum.IsDefined(request.Action)
            || request.Action != ModulePackageAction.Install && (range is not null || version is null))
            throw new ApiException(new ApiError(ApiErrorCodes.ArgumentInvalid,
                "A package change requires a known action and one exact version."));
        return request with { ModuleId = moduleId, Version = version, Range = range };
    }

    /// <inheritdoc />
    public Task<ModuleRegistryPage> QueryModuleRegistryAsync(
        ModuleRegistryQuery? query = null,
        CancellationToken ct = default)
    {
        var request = query ?? new ModuleRegistryQuery();
        return GuardAsync(async token =>
        {
            var source = Require(_deps.Modules, "modules");
            var observation = await source
                .ReadRegistryAsync(request.Refresh, token)
                .ConfigureAwait(false);
            var state = Snapshot();
            var page = ApiPaging.Slice(
                observation.Modules,
                request.Page,
                EffectPlanner.Fingerprint(
                    "module-registry", request.Refresh ? "refresh" : "cached"),
                state);
            return new ModuleRegistryPage(
                page.Items,
                page.NextCursor,
                page.Generation,
                page.StateRevision,
                page.DaemonEpoch,
                observation.Source,
                observation.Name,
                observation.IssuedAt,
                observation.ExpiresAt,
                observation.Stale,
                observation.Warning,
                observation.Sources,
                observation.HiddenForPlatform);
        }, ct);
    }

    private static ApplicationInstallTriggerSnapshot CanonicalizeTriggerSnapshot(
        ApplicationInstallTriggerSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.Failed,
                "The application-install trigger source returned no snapshot."));
        }

        return ApplicationInstallTriggerVocabulary.Canonicalize(
            snapshot.Triggers,
            snapshot.ObservedAt,
            snapshot.FromCache);
    }
}
