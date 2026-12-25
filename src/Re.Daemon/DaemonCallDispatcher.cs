using System.Globalization;
using Re.Application;
using Re.Application.Api;
using Re.Daemon.Protocol;
using Re.LauncherHost;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>Typed result of routing one decoded call before any frame is written.</summary>
internal abstract record DaemonDispatchResult;

internal sealed record DaemonReplyResult(DaemonReply Reply) : DaemonDispatchResult;

internal sealed record DaemonOperationStreamResult(
    IAsyncEnumerable<OperationEvent> Events) : DaemonDispatchResult;

internal sealed record DaemonStateStreamResult(
    StateCursor Cursor, StateQuery? Filter) : DaemonDispatchResult;

internal sealed record DaemonStopResult(int GraceSeconds, bool CancelActive) : DaemonDispatchResult;

/// <summary>Maps every closed <see cref="DaemonCall"/> variant to the single process-scoped core:
/// operation/state queries and streams and daemon control run over <see cref="LauncherRuntime"/>
/// directly, while every other query, plan, single-step call and operation start resolves the
/// current generation API pointer per call (never cached across requests). The host generation's
/// leased API owns generation leases; this dispatcher only maps typed values and errors.</summary>
internal sealed class DaemonCallDispatcher
{
    private readonly DaemonProcess _server;
    private readonly LauncherRuntime _launcher;

    internal DaemonCallDispatcher(DaemonProcess server, LauncherRuntime launcher)
    {
        _server = server ?? throw new ArgumentNullException(nameof(server));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
    }

    internal async Task<DaemonDispatchResult> DispatchAsync(
        DaemonCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        ct.ThrowIfCancellationRequested();
        var core = _launcher.Core;
        switch (call)
        {
            // ---- Process-scoped operations (generation-independent; survive reload/drain) ----
            case QueryOperationsCall query:
                return Reply(new OperationsPageReply(
                    await core.Operations.QueryOperationsAsync(query.Query, ct).ConfigureAwait(false)));
            case GetOperationCall get:
                return Reply(new OperationSummaryReply(
                    await core.Operations.GetOperationAsync(get.OperationId, ct).ConfigureAwait(false)));
            case GetOperationOutcomeCall outcome:
                return Reply(DaemonOutcomeMapper.ToReply(
                    await core.Operations.GetOperationOutcomeRecordAsync(outcome.OperationId, ct)
                        .ConfigureAwait(false)));
            case WatchOperationCall watch:
                {
                    if (watch.AfterSequence < 0)
                        throw InvalidArgument("The operation replay sequence must not be negative.");
                    // The stream pump owns the watch lifetime token; the call token ends when the
                    // stream-open acknowledgement is sent and must not cancel the tail. Defer the
                    // coordinator call until the stream is opened so a missing operation ends the
                    // opened stream with StreamError(operation.not-found), matching trimmed history,
                    // instead of failing the call with a unary ErrorFrame.
                    var events = WatchOperationDeferredAsync(
                        core.Operations, watch.OperationId, watch.AfterSequence);
                    return new DaemonOperationStreamResult(events);
                }
            case WatchStateCall watchState:
                {
                    var cursor = watchState.Cursor
                        ?? throw InvalidArgument("A state watch requires a cursor.");
                    if (string.IsNullOrWhiteSpace(cursor.CatalogGeneration))
                        throw InvalidArgument("The state cursor requires a catalog generation.");
                    return new DaemonStateStreamResult(cursor, watchState.Filter);
                }
            case CancelOperationCall cancel:
                return Reply(new CancelReply(
                    await core.Operations.CancelOperationAsync(cancel.OperationId, ct)
                        .ConfigureAwait(false)));
            case AnswerPromptCall answer:
                return Reply(new PromptAnswerReply(
                    await core.Operations.AnswerPromptAsync(
                        answer.OperationId, answer.Answer, ct).ConfigureAwait(false)));

            // ---- Daemon control ----
            case AcknowledgeResyncCall acknowledge:
                return Reply(AcknowledgeResync(acknowledge, core));
            case StatusCall:
                return Reply(new StatusReply(_server.BuildStatusSnapshot()));
            case StopCall stop:
                return new DaemonStopResult(
                    Math.Clamp(stop.GraceSeconds, 0, 3600), stop.CancelActive);
            case DrainCall drain:
                return await DrainAsync(drain.TimeoutSeconds, ct).ConfigureAwait(false);
            case CancelDrainCall:
                _server.ClearDraining();
                _launcher.Generations.CancelDrain();
                return Reply(new ControlOkReply());
            case ReloadCall:
                return await ReloadAsync(ct).ConfigureAwait(false);

            // ---- Generation-scoped application API ----
            default:
                return await DispatchGenerationAsync(call, ct).ConfigureAwait(false);
        }
    }

    private static AcknowledgeResyncReply AcknowledgeResync(
        AcknowledgeResyncCall call, ApplicationCore core)
    {
        var cursor = call.Cursor;
        if (cursor is null)
            throw InvalidArgument("A resync acknowledgement requires a state cursor.");
        if (string.IsNullOrWhiteSpace(cursor.CatalogGeneration))
            throw InvalidArgument("The resync cursor requires a catalog generation.");
        if (string.IsNullOrWhiteSpace(cursor.DaemonEpoch))
            throw InvalidArgument("The resync cursor requires a daemon epoch.");
        if (cursor.CatalogGeneration.Length > DaemonLimits.MaxResyncCursorTokenChars)
            throw InvalidArgument("The resync cursor catalog generation exceeds its bound.");
        if (cursor.DaemonEpoch.Length > DaemonLimits.MaxResyncCursorTokenChars)
            throw InvalidArgument("The resync cursor daemon epoch exceeds its bound.");
        if (cursor.Revision < 0)
            throw InvalidArgument("The resync cursor revision must not be negative.");
        if (!core.State.TryValidateResumeCursor(
                cursor, out var reason, out var snapshot, out var trustMode))
        {
            var details = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["reason"] = reason ?? StateResyncReasons.CursorOutOfRange,
                ["expectedDaemonEpoch"] = cursor.DaemonEpoch ?? string.Empty,
                ["actualDaemonEpoch"] = snapshot.DaemonEpoch,
                ["expectedCatalogGeneration"] = cursor.CatalogGeneration ?? string.Empty,
                ["actualCatalogGeneration"] = snapshot.CatalogGeneration,
                ["expectedRevision"] = cursor.Revision.ToString(CultureInfo.InvariantCulture),
                ["actualRevision"] = snapshot.Revision.ToString(CultureInfo.InvariantCulture),
            };
            throw new ApiException(DaemonServerErrors.Bound(new ApiError(
                DaemonErrorCodes.ReloadRequired,
                "The resync cursor does not match the current daemon state; refresh snapshots "
                + "before acknowledging.",
                details)));
        }
        return new AcknowledgeResyncReply(
            new StateCursor(snapshot.Revision, snapshot.CatalogGeneration, snapshot.DaemonEpoch),
            snapshot.CatalogDigest,
            trustMode);
    }

    private async Task<DaemonDispatchResult> DispatchGenerationAsync(
        DaemonCall call, CancellationToken ct)
    {
        var api = CurrentApi();
        switch (call)
        {
            case GetOverviewCall query:
                {
                    var overview = await api.GetOverviewAsync(query.Query, ct)
                        .ConfigureAwait(false);
                    return Reply(new OverviewReply(overview.Surfaces.Count == 0
                        ? overview
                        : overview with
                        {
                            Surfaces = overview.Surfaces
                                .Select(ApiRedaction.Redact)
                                .ToArray(),
                        }));
                }
            case EditSurfaceCall edit:
                return Reply(new SurfaceReply(
                    await EditSurfaceAsync(api, edit.Edit, ct).ConfigureAwait(false)));
            case PlanSurfaceInstallCall planInstall:
                return Reply(new EffectPlanReply(
                    await PlanSurfaceInstallAsync(api, planInstall.Request, ct)
                        .ConfigureAwait(false)));
            case PlanSurfaceFormCall planForm:
                return Reply(new EffectPlanReply(
                    await PlanSurfaceFormAsync(api, planForm.Request, ct)
                        .ConfigureAwait(false)));
            case PlanSurfaceExchangeCall planExchange:
                return Reply(new EffectPlanReply(
                    await PlanSurfaceExchangeAsync(api, planExchange.Request, ct)
                        .ConfigureAwait(false)));
            case ExchangeSurfaceCall exchange:
                return Reply(new SurfaceExchangeReply(
                    await ExchangeSurfaceAsync(api, exchange.Request, ct)
                        .ConfigureAwait(false)));
            case GetGameCall game:
                return Reply(new GameReply(
                    await api.GetGameAsync(game.GameId, ct).ConfigureAwait(false)));
            case GetDoctorReportCall:
                return Reply(new DoctorReportReply(
                    await api.GetDoctorReportAsync(ct).ConfigureAwait(false)));
            case QueryInstanceDiagnosticsCall diagnostics:
                return Reply(new InstanceDiagnosticsReply(
                    await api.QueryInstanceDiagnosticsAsync(diagnostics.Query, ct)
                        .ConfigureAwait(false)));
            case GetLastInstanceDiagnosticsCall lastDiagnostics:
                return Reply(new LastInstanceDiagnosticsReply(
                    await api.GetLastInstanceDiagnosticsAsync(
                            lastDiagnostics.GameId, lastDiagnostics.InstanceId, ct)
                        .ConfigureAwait(false)));
            case ReadInstanceLogCall log:
                return Reply(new InstanceLogReply(
                    await api.ReadInstanceLogAsync(log.Query, ct).ConfigureAwait(false)));

            case QueryTargetsCall query:
                return Reply(new TargetsPageReply(
                    await api.QueryTargetsAsync(query.Query, ct).ConfigureAwait(false)));
            case GetTargetCall target:
                return Reply(new TargetReply(
                    await api.GetTargetAsync(target.GameId, target.TargetId, ct)
                        .ConfigureAwait(false)));
            case PlanTargetSwitchCall plan:
                return Reply(new EffectPlanReply(
                    await api.PlanTargetSwitchAsync(plan.GameId, plan.TargetId, ct)
                        .ConfigureAwait(false)));
            case QueryCheckpointsCall query:
                return Reply(new CheckpointsPageReply(
                    await api.QueryCheckpointsAsync(query.Query, ct).ConfigureAwait(false)));
            case PreviewLaunchCall preview:
                return Reply(new LaunchPlanReply(
                    await api.PreviewLaunchAsync(preview.Command, ct).ConfigureAwait(false)));

            case QueryContentProfilesCall query:
                return Reply(new ContentProfilesPageReply(
                    await api.QueryContentProfilesAsync(query.Query, ct).ConfigureAwait(false)));
            case GetContentProfileCall profile:
                return Reply(new ContentProfileReply(
                    await api.GetContentProfileAsync(profile.GameId, profile.InstanceId, ct)
                        .ConfigureAwait(false)));
            case SearchContentCall search:
                return Reply(new ContentSearchPageReply(
                    await api.SearchContentAsync(search.Query, ct).ConfigureAwait(false)));
            case PlanContentCall plan:
                return Reply(new ContentPlanReply(
                    await api.PlanContentAsync(plan.Command, ct).ConfigureAwait(false)));
            case SetContentEnabledCall toggle:
                return Reply(new ContentProfileReply(
                    await api.SetContentEnabledAsync(toggle.Command, ct).ConfigureAwait(false)));
            case ReorderContentCall reorder:
                return Reply(new ContentProfileReply(
                    await api.ReorderContentAsync(reorder.Command, ct).ConfigureAwait(false)));
            case SortContentCall sort:
                return Reply(new ContentProfileReply(
                    await api.SortContentAsync(sort.Command, ct).ConfigureAwait(false)));
            case GetDeploymentStateCall deployment:
                return Reply(new DeploymentStateReply(
                    await api.GetDeploymentStateAsync(deployment.Query, ct).ConfigureAwait(false)));
            case PlanDeploymentCall plan:
                return Reply(new DeploymentPlanReply(
                    await api.PlanDeploymentAsync(plan.Query, ct).ConfigureAwait(false)));
            case VerifyDeploymentCall verify:
                return Reply(new DeploymentVerificationReply(
                    await api.VerifyDeploymentAsync(verify.Query, ct).ConfigureAwait(false)));
            case PlanDeploymentPurgeCall plan:
                return Reply(new EffectPlanReply(
                    await api.PlanDeploymentPurgeAsync(plan.Query, ct).ConfigureAwait(false)));
            case QueryPackGenerationsCall query:
                return Reply(new PackGenerationsPageReply(
                    await api.QueryPackGenerationsAsync(query.Query, ct).ConfigureAwait(false)));
            case CheckPackCall check:
                return Reply(new PackCheckReply(
                    await api.CheckPackAsync(check.Query, ct).ConfigureAwait(false)));
            case PlanPackApplyCall plan:
                return Reply(new EffectPlanReply(
                    await api.PlanPackApplyAsync(plan.Query, ct).ConfigureAwait(false)));
            case PlanPackRollbackCall plan:
                return Reply(new EffectPlanReply(
                    await api.PlanPackRollbackAsync(plan.Query, ct).ConfigureAwait(false)));
            case QueryContentUpdatesCall query:
                return Reply(new ContentUpdatesPageReply(
                    await api.QueryContentUpdatesAsync(query.Query, ct).ConfigureAwait(false)));
            case PlanContentUpdateCheckCall plan:
                return Reply(new EffectPlanReply(
                    await api.PlanContentUpdateCheckAsync(plan.Query, ct).ConfigureAwait(false)));
            case SetContentUpdatePolicyCall policy:
                return Reply(new ContentUpdatePolicyReply(
                    await api.SetContentUpdatePolicyAsync(policy.Command, ct).ConfigureAwait(false)));
            case PlanContentUpdateCall plan:
                return Reply(new EffectPlanReply(
                    await api.PlanContentUpdateAsync(plan.Query, ct).ConfigureAwait(false)));
            case QueryAccountsCall accounts:
                return Reply(new AccountsReply(
                    await api.QueryAccountsAsync(accounts.Query, ct).ConfigureAwait(false)));
            case QueryAccountBindingsCall bindings:
                return Reply(new AccountBindingsPageReply(
                    await api.QueryAccountBindingsAsync(bindings.ConsumerId, bindings.Page, ct)
                        .ConfigureAwait(false)));
            case SetAccountBindingCall binding:
                return Reply(new AccountBindingReply(
                    await api.SetAccountBindingAsync(
                            binding.ConsumerId, binding.AccountId, binding.Consent, ct)
                        .ConfigureAwait(false)));

            case GetSettingsCall:
                return Reply(new SettingsReply(
                    await api.GetSettingsAsync(ct).ConfigureAwait(false)));
            case GetSettingCall setting:
                return Reply(new SettingReply(
                    await api.GetSettingAsync(setting.Key, ct).ConfigureAwait(false)));
            case SetSettingCall setting:
                return Reply(new SettingReply(
                    await api.SetSettingAsync(setting.Key, setting.Value, setting.Consent, ct)
                        .ConfigureAwait(false)));
            case GetLocalIdentityCall:
                return Reply(new LocalIdentityReply(
                    await api.GetLocalIdentityAsync(ct).ConfigureAwait(false)));
            case RenameLocalIdentityCall rename:
                return Reply(new LocalIdentityReply(
                    await api.RenameLocalIdentityAsync(
                            rename.DisplayName, rename.Consent, ct)
                        .ConfigureAwait(false)));

            case QueryModulesCall modules:
                return Reply(new ModulesReply(
                    await api.QueryModulesAsync(modules.Query, ct).ConfigureAwait(false)));
            case GetModuleCall module:
                return Reply(new ModuleDetailReply(
                    await api.GetModuleAsync(module.ModuleId, ct).ConfigureAwait(false)));
            case QueryModuleRegistryCall registry:
                return Reply(new ModuleRegistryReply(
                    await api.QueryModuleRegistryAsync(registry.Query, ct).ConfigureAwait(false)));
            case QueryApplicationInstallTriggersCall triggers:
                return Reply(new ApplicationInstallTriggersReply(
                    await api.QueryApplicationInstallTriggersAsync(triggers.Refresh, ct)
                        .ConfigureAwait(false)));
            case PlanModuleInstallCall planInstall:
                return Reply(new ModuleInstallPlanReply(
                    await api.PlanModuleInstallAsync(planInstall.Request, ct).ConfigureAwait(false)));
            case PlanModuleUnsandboxedGrantCall planGrant:
                return Reply(new ModuleUnsandboxedPlanReply(
                    await api.PlanModuleUnsandboxedGrantAsync(planGrant.ModuleId, ct)
                        .ConfigureAwait(false)));
            case PlanModuleUnsandboxedRevokeCall planRevoke:
                return Reply(new ModuleUnsandboxedPlanReply(
                    await api.PlanModuleUnsandboxedRevokeAsync(planRevoke.ModuleId, ct)
                        .ConfigureAwait(false)));

            // ---- Operation starts: client-supplied idempotency key, typed handle ----
            case SelectTargetCall start:
                return await StartedAsync(
                    api.SelectTargetAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case CreateTargetCall start:
                return await StartedAsync(
                    api.CreateTargetAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case DeleteTargetCall start:
                return await StartedAsync(
                    api.DeleteTargetAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case CreateCheckpointCall start:
                return await StartedAsync(
                    api.CreateCheckpointAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case RestoreCheckpointCall start:
                return await StartedAsync(
                    api.RestoreCheckpointAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case LaunchCall start:
                return await StartedAsync(
                    api.LaunchAsync(start.Command, start.Consent, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case ApplyContentCall start:
                return await StartedAsync(
                    api.ApplyContentAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case ApplyDeploymentCall start:
                return await StartedAsync(
                    api.ApplyDeploymentAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case IngestDeploymentCall start:
                return await StartedAsync(
                    api.IngestDeploymentAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case PurgeDeploymentCall start:
                return await StartedAsync(
                    api.PurgeDeploymentAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case ApplyPackCall start:
                return await StartedAsync(
                    api.ApplyPackAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case PinPackCall start:
                return await StartedAsync(
                    api.PinPackAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case RollbackPackCall start:
                return await StartedAsync(
                    api.RollbackPackAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case CheckContentUpdateCall start:
                return await StartedAsync(
                    api.CheckContentUpdateAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case ApplyContentUpdateCall start:
                return await StartedAsync(
                    api.ApplyContentUpdateAsync(start.Command, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case StartLoginCall start:
                return await StartedAsync(
                    api.StartLoginAsync(
                        start.Command, start.Consent, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case RefreshAccountCall start:
                return await StartedAsync(
                    api.RefreshAccountAsync(
                        start.AccountId, start.Consent, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case RemoveAccountCall start:
                return await StartedAsync(
                    api.RemoveAccountAsync(
                        start.AccountId, start.Consent, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case InstallModuleCall start:
                return await StartedAsync(
                    api.InstallModuleAsync(
                        start.Request, start.Consent, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case InstallSurfacePackageCall start:
                return await StartedAsync(
                    StartSurfaceInstallAsync(
                        api, start.Request, start.Consent, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case SubmitSurfaceFormCall start:
                return await StartedAsync(
                    StartSurfaceFormAsync(
                        api, start.Request, start.Consent, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case SubmitSurfaceExchangeCall start:
                return Reply(new SurfaceExchangeReply(
                    await SubmitSurfaceExchangeAsync(
                        api, start.Request, start.Consent, ct).ConfigureAwait(false)));
            case GrantModuleUnsandboxedCall start:
                return await StartedAsync(
                    api.GrantModuleUnsandboxedAsync(
                        start.ModuleId, start.Consent, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);
            case RevokeModuleUnsandboxedCall start:
                return await StartedAsync(
                    api.RevokeModuleUnsandboxedAsync(
                        start.ModuleId, start.Consent, start.IdempotencyKey, ct), ct)
                    .ConfigureAwait(false);

            default:
                throw new ApiException(DaemonServerErrors.Bound(new ApiError(
                    DaemonErrorCodes.UnsupportedMethod,
                    "The call discriminator has no handler in this daemon.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["method"] = call.GetType().Name,
                    })));
        }
    }

    private static async Task<ModuleSurface> EditSurfaceAsync(
        IApplicationApi api, SurfaceEdit edit, CancellationToken ct)
    {
        if (api is not ISurfaceApi surfaces)
        {
            throw SurfaceInstallUnavailable(
                "Surface editing is not provided by this daemon generation.",
                "surfaces");
        }
        var updated = await surfaces.EditSurfaceAsync(edit, ct).ConfigureAwait(false);
        return ApiRedaction.Redact(updated);
    }

    private static async Task<EffectPlanView> PlanSurfaceInstallAsync(
        IApplicationApi api, SurfaceInstallRequest request, CancellationToken ct)
    {
        if (api is not ISurfaceInstallApi installs)
        {
            throw SurfaceInstallUnavailable(
                "Surface package installation is not provided by this daemon generation.",
                "surfaceInstall");
        }
        return await installs.PlanSurfaceInstallAsync(request, ct).ConfigureAwait(false);
    }

    private static Task<OperationHandle<bool>> StartSurfaceInstallAsync(
        IApplicationApi api,
        SurfaceInstallRequest request,
        ConsentGrant consent,
        string idempotencyKey,
        CancellationToken ct)
    {
        if (api is not ISurfaceInstallApi installs)
        {
            throw SurfaceInstallUnavailable(
                "Surface package installation is not provided by this daemon generation.",
                "surfaceInstall");
        }
        return installs.InstallSurfacePackageAsync(request, consent, idempotencyKey, ct);
    }

    private static async Task<EffectPlanView> PlanSurfaceFormAsync(
        IApplicationApi api, SurfaceFormRequest request, CancellationToken ct)
    {
        if (api is not ISurfaceFormApi forms)
        {
            throw SurfaceFormUnavailable(
                "Surface forms are not provided by this daemon generation.");
        }
        SurfaceFormRequestGuard.EnsureValid(request);
        return await forms.PlanSurfaceFormAsync(request, ct).ConfigureAwait(false);
    }

    private static Task<OperationHandle<bool>> StartSurfaceFormAsync(
        IApplicationApi api,
        SurfaceFormRequest request,
        ConsentGrant consent,
        string idempotencyKey,
        CancellationToken ct)
    {
        if (api is not ISurfaceFormApi forms)
        {
            throw SurfaceFormUnavailable(
                "Surface forms are not provided by this daemon generation.");
        }
        SurfaceFormRequestGuard.EnsureValid(request);
        return forms.SubmitSurfaceFormAsync(request, consent, idempotencyKey, ct);
    }

    private static async Task<EffectPlanView> PlanSurfaceExchangeAsync(
        IApplicationApi api, SurfaceExchangeRequest request, CancellationToken ct)
    {
        if (api is not ISurfaceExchangeApi exchanges)
        {
            throw SurfaceExchangeUnavailable(
                "Private surface exchange is not provided by this daemon generation.");
        }
        SurfaceExchangeRequestGuard.EnsureValid(request);
        return await exchanges.PlanSurfaceExchangeAsync(request, ct).ConfigureAwait(false);
    }

    private static async Task<SurfaceExchangeResult> ExchangeSurfaceAsync(
        IApplicationApi api, SurfaceExchangeRequest request, CancellationToken ct)
    {
        if (api is not ISurfaceExchangeApi exchanges)
        {
            throw SurfaceExchangeUnavailable(
                "Private surface exchange is not provided by this daemon generation.");
        }
        SurfaceExchangeRequestGuard.EnsureValid(request);
        return await exchanges.ExchangeSurfaceAsync(request, ct).ConfigureAwait(false);
    }

    private static async Task<SurfaceExchangeResult> SubmitSurfaceExchangeAsync(
        IApplicationApi api,
        SurfaceExchangeRequest request,
        ConsentGrant consent,
        CancellationToken ct)
    {
        if (api is not ISurfaceExchangeApi exchanges)
        {
            throw SurfaceExchangeUnavailable(
                "Private surface exchange is not provided by this daemon generation.");
        }
        SurfaceExchangeRequestGuard.EnsureValid(request);
        return await exchanges.SubmitSurfaceExchangeAsync(request, consent, ct)
            .ConfigureAwait(false);
    }

    private static ApiException SurfaceExchangeUnavailable(string message) =>
        new(DaemonServerErrors.Bound(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            message,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = "surfaceExchange",
            })));

    private static ApiException SurfaceFormUnavailable(string message) =>
        new(DaemonServerErrors.Bound(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            message,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = "surfaceForm",
            })));

    private static ApiException SurfaceInstallUnavailable(string message, string capability) =>
        new(DaemonServerErrors.Bound(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            message,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["capability"] = capability,
            })));

    private IApplicationApi CurrentApi()
    {
        try
        {
            return _launcher.Generations.Current.Api;
        }
        catch (ObjectDisposedException)
        {
            throw new ApiException(DaemonServerErrors.Bound(new ApiError(
                DaemonErrorCodes.ShuttingDown,
                "The daemon is shutting down; the generation is no longer available.")));
        }
        catch (InvalidOperationException)
        {
            throw new ApiException(DaemonServerErrors.Bound(new ApiError(
                DaemonErrorCodes.Unavailable,
                "No daemon generation is current.")));
        }
    }

    private async Task<DaemonDispatchResult> StartedAsync<T>(
        Task<OperationHandle<T>> start, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(start);
        var handle = await start.ConfigureAwait(false);
        var summary = await _launcher.Core.Operations
            .GetOperationAsync(handle.OperationId, ct)
            .ConfigureAwait(false)
            ?? new OperationSummary(
                handle.OperationId,
                handle.OperationId,
                "daemon.operation",
                OperationStatus.Running,
                0,
                null,
                _launcher.Time.GetUtcNow(),
                null,
                0)
            {
                PendingPrompts = [],
            };
        return Reply(new OperationStartedReply(
            handle.OperationId, handle.AlreadyRunning, summary));
    }

    private async Task<DaemonDispatchResult> DrainAsync(
        int timeoutSeconds, CancellationToken ct)
    {
        if (timeoutSeconds < 0)
            throw InvalidArgument("The drain timeout must not be negative.");
        if (_server.IsShuttingDown)
            throw ShuttingDown();
        var seconds = Math.Min(timeoutSeconds, 3600);
        _server.MarkDraining();
        var drained = await _launcher.Generations
            .DrainAsync(TimeSpan.FromSeconds(seconds), ct)
            .ConfigureAwait(false);
        if (drained)
            return Reply(new DrainReply(true));
        var active = _launcher.Core.Operations.ActiveOperationIds();
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["activeCount"] = active.Count.ToString(CultureInfo.InvariantCulture),
            ["activeOperationIds"] = string.Join(",", active.Take(32)),
        };
        throw new ApiException(DaemonServerErrors.Bound(new ApiError(
            ApiErrorCodes.DaemonBusy,
            "The daemon still has active operations after the drain timeout.",
            details)));
    }

    private async Task<DaemonDispatchResult> ReloadAsync(CancellationToken ct)
    {
        if (_server.IsShuttingDown)
            throw ShuttingDown();
        HostGeneration previous;
        try
        {
            previous = _launcher.Generations.Current;
        }
        catch (ObjectDisposedException)
        {
            throw ShuttingDown();
        }
        HostGeneration next;
        try
        {
            next = await _launcher.Generations.ReloadAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ObjectDisposedException)
        {
            throw ShuttingDown();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new ApiException(DaemonServerErrors.Bound(new ApiError(
                ApiErrorCodes.CatalogReloadFailed,
                "The catalog reload failed; the previous generation remains current.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["reason"] = ApiRedaction.RedactText(exception.Message),
                })));
        }
        var changed = LauncherGenerationFactory.ChangedModules(
            previous.CatalogSnapshot, next.CatalogSnapshot);
        return Reply(new ReloadReply(
            next.CatalogGeneration,
            next.CatalogDigest,
            next.TrustMode,
            next.ModuleContractVersion,
            changed));
    }

    private static async IAsyncEnumerable<OperationEvent> WatchOperationDeferredAsync(
        IOperationsApi operations,
        string operationId,
        long afterSequence,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var evt in operations
            .WatchOperationAsync(operationId, afterSequence, ct)
            .WithCancellation(ct)
            .ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    private static DaemonReplyResult Reply(DaemonReply reply) => new(reply);

    private static ApiException InvalidArgument(string message) =>
        new(DaemonServerErrors.Bound(new ApiError(ApiErrorCodes.ArgumentInvalid, message)));

    private static ApiException ShuttingDown() =>
        new(DaemonServerErrors.Bound(new ApiError(
            DaemonErrorCodes.ShuttingDown,
            "The daemon is shutting down and refuses new work.")));
}
