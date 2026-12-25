using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Api;
using Re.Application.Doctor;
using Re.Host;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Product.Api;

namespace Re.LauncherHost;

/// <summary>One live daemon module generation: its loaded module set/plugin host/services,
/// generation-scoped typed application API, placement map and operation dispatcher. Requests that
/// start an operation retain a <see cref="GenerationLease"/> until the operation reaches its
/// terminal state; a retired generation is deactivated and unloaded only after its last lease is
/// released.</summary>
internal sealed class HostGeneration : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly ApplicationCore _core;
    private readonly IStore? _store;
    private ApplicationApi? _rawApi;
    private readonly ModuleTrustPolicy _trustPolicy;
    private readonly TaskCompletionSource _disposed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly LeasedApplicationApi _api;
    private PendingGeneration? _generation;
    private DaemonOperationScheduler? _scheduler;
    private Task? _schedulerStop;
    private int _leases;
    private int _activeOperations;
    private bool _retired;
    private bool _disposeStarted;
    private bool _draining;
    private int _disposedFlag;

    internal HostGeneration(
        ApplicationCore core,
        PendingGeneration generation,
        ApplicationApi rawApi,
        ModuleOperationDispatcher dispatcher,
        IStore? store = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(generation);
        ArgumentNullException.ThrowIfNull(rawApi);
        ArgumentNullException.ThrowIfNull(dispatcher);
        _core = core;
        _store = store;
        _rawApi = rawApi;
        _trustPolicy = generation.TrustPolicy;
        _generation = generation;
        CatalogSnapshot = generation.CatalogSnapshot;
        Placement = generation.Placement;
        Dispatcher = dispatcher;
        _api = new LeasedApplicationApi(this, rawApi);
    }

    internal ModuleCatalogSnapshot CatalogSnapshot { get; }
    internal ModulePlacementMap Placement { get; }
    internal ModuleOperationDispatcher Dispatcher { get; }
    internal string CatalogGeneration => CatalogSnapshot.Generation;
    internal string CatalogDigest => CatalogSnapshot.Digest;
    internal string TrustMode => TrustModeOf(_trustPolicy);
    internal ModuleTrustPolicy TrustPolicy => _trustPolicy;
    internal string ModuleContractVersion { get; } = ModuleContract.Version.ToString(
        System.Globalization.CultureInfo.InvariantCulture);

    internal IApplicationApi Api => _api;

    /// <summary>Whether the underlying generation API actually supports surface package
    /// installation; the leased wrapper never advertises more than its inner implementation.</summary>
    internal bool SupportsSurfaceInstall
    {
        get
        {
            lock (_gate)
                return _rawApi is ISurfaceInstallApi;
        }
    }

    /// <summary>Whether the underlying generation API actually supports provider-owned surface
    /// forms; the leased wrapper never advertises more than its inner implementation.</summary>
    internal bool SupportsSurfaceForm
    {
        get
        {
            lock (_gate)
                return _rawApi is ISurfaceFormApi;
        }
    }

    /// <summary>Whether the underlying generation API actually supports private surface
    /// exchange; the leased wrapper never advertises more than its inner implementation.</summary>
    internal bool SupportsSurfaceExchange
    {
        get
        {
            lock (_gate)
                return _rawApi is ISurfaceExchangeApi;
        }
    }

    internal int ActiveLeases
    {
        get
        {
            lock (_gate)
                return _leases;
        }
    }

    internal bool IsRetired
    {
        get
        {
            lock (_gate)
                return _retired;
        }
    }

    internal bool IsDisposed => Volatile.Read(ref _disposedFlag) != 0;

    internal bool IsDraining
    {
        get
        {
            lock (_gate)
                return _draining;
        }
    }

    internal Task Disposed => _disposed.Task;

    /// <summary>Process host component store used for durable host-owned records (for example
    /// scheduled-operation dedup keys) that outlive operation retention.</summary>
    internal IStore? Store => _store;

    internal int ActiveOperations
    {
        get
        {
            lock (_gate)
                return _activeOperations;
        }
    }

    /// <summary>Refuses new operation starts while queries/streams keep serving. Existing
    /// operations retain their leases and complete normally.</summary>
    internal void BeginDrain()
    {
        lock (_gate)
        {
            if (!_retired && !_disposeStarted)
                _draining = true;
        }
    }

    internal void CancelDrain()
    {
        lock (_gate)
            _draining = false;
    }

    internal PendingGeneration Generation => Volatile.Read(ref _generation) ?? throw DisposedException();

    internal LauncherModuleSet Modules => Generation.Modules;
    internal PluginHost Host => Generation.Host;
    internal ModuleServices Services => Generation.Services;

    internal void AttachScheduler(DaemonOperationScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        _scheduler = scheduler;
    }

    internal void StartScheduler(CancellationToken ct)
    {
        var scheduler = Volatile.Read(ref _scheduler)
            ?? throw new InvalidOperationException(
                "The daemon generation has no scheduled-operation host attached.");
        if (IsRetired)
        {
            throw new InvalidOperationException(
                "A retired daemon generation cannot start scheduled operations.");
        }
        scheduler.Start(ct);
    }

    /// <summary>Starts one typed operation through the shared process coordinator and binds it
    /// to this generation with a lease until terminal completion. Used by trusted host flows (the
    /// scheduled-update host) and by in-process operation tests; module placement still goes
    /// through <see cref="Dispatcher"/> before any module work runs.</summary>
    internal Task<OperationHandle<T>> StartOperationAsync<T>(
        string idempotencyKey,
        string requestFingerprint,
        string title,
        string kind,
        HostedOperationWork<T> work,
        string? gameId = null,
        string? targetId = null,
        string? moduleId = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestFingerprint);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(work);
        return TrackOperation(() => _core.Operations.StartAsync<T>(
            idempotencyKey,
            requestFingerprint,
            title,
            kind,
            async (context, token) =>
            {
                var hosted = new HostedOperationContext(
                    context.OperationId,
                    token,
                    progress => context.ReportProgress(progress),
                    (level, message) => context.Log(level, message),
                    (prompt, promptToken) => context.PromptAsync(prompt, promptToken));
                var outcome = await work(hosted, token).ConfigureAwait(false);
                return outcome.Status switch
                {
                    OperationStatus.Succeeded => OperationRunResult<T>.Success(
                        outcome.Value!, outcome.Diagnostics),
                    OperationStatus.Canceled => OperationRunResult<T>.Canceled(
                        outcome.Value, outcome.Error, outcome.Diagnostics),
                    OperationStatus.RecoveryRequired => OperationRunResult<T>.RecoveryRequired(
                        outcome.Error ?? new ApiError(
                            ApiErrorCodes.Failed,
                            "The operation requires explicit recovery."),
                        outcome.Value,
                        outcome.Diagnostics),
                    OperationStatus.Failed => OperationRunResult<T>.Failure(
                        outcome.Error ?? new ApiError(
                            ApiErrorCodes.Failed,
                            "The operation did not complete."),
                        outcome.Value,
                        outcome.Diagnostics),
                    _ => OperationRunResult<T>.Failure(
                        new ApiError(
                            ApiErrorCodes.Failed,
                            "The hosted operation returned a non-terminal status."),
                        outcome.Value,
                        outcome.Diagnostics),
                };
            },
            gameId: gameId,
            targetId: targetId,
            moduleId: moduleId,
            ct: ct));
    }

    /// <summary>Starts the planned, placement-gated scheduled content-update operation through the
    /// generation's typed API implementation. The operation holds this generation's lease until
    /// terminal state like any other typed operation.</summary>
    internal Task<OperationHandle<ContentUpdateResult>> StartScheduledContentUpdateAsync(
        string gameId,
        string? instanceId,
        ContentUpdatePolicy policy,
        string policyRevision,
        string dueWindow,
        string idempotencyKey,
        string? moduleId = null,
        CancellationToken ct = default)
    {
        var rawApi = Volatile.Read(ref _rawApi) ?? throw DisposedException();
        return TrackOperation(() => rawApi.ApplyScheduledContentUpdateAsync(
            gameId,
            instanceId,
            policy,
            policyRevision,
            dueWindow,
            idempotencyKey,
            moduleId,
            ct));
    }

    internal Task<OperationHandle<T>> TrackOperation<T>(
        Func<Task<OperationHandle<T>>> start)
    {
        ArgumentNullException.ThrowIfNull(start);
        var lease = AcquireOperationLease();
        return TrackCore(start, lease);

        static async Task<OperationHandle<T>> TrackCore(
            Func<Task<OperationHandle<T>>> start,
            GenerationLease lease)
        {
            OperationHandle<T> handle;
            try
            {
                handle = await start().ConfigureAwait(false);
            }
            catch
            {
                lease.Dispose();
                throw;
            }
            // The generation stays leased until the local operation reaches its terminal state,
            // mirroring the earlier eager completion observation; the wrapped handle keeps the
            // lease through every WaitAsync caller and releases it on every terminal path.
            var completion = CompleteAndRelease(
                handle.WaitAsync(CancellationToken.None), lease);
            return new OperationHandle<T>(
                handle.OperationId,
                handle.AlreadyRunning,
                ct => completion.WaitAsync(ct),
                handle.Watch);
        }

        static async Task<OperationOutcome<T>> CompleteAndRelease(
            Task<OperationOutcome<T>> completion,
            GenerationLease lease)
        {
            try
            {
                return await completion.ConfigureAwait(false);
            }
            finally
            {
                lease.Dispose();
            }
        }
    }

    /// <summary>Leases one non-operation API call for its full asynchronous lifetime. Queries,
    /// plans, doctor, search and accounts calls execute generation-owned module services, so a
    /// reload cannot dispose/unload the generation while they are in flight. Drain only refuses new
    /// operation starts, so queries keep serving through AcquireLease(allowDrain: true).</summary>
    internal async Task<T> TrackCall<T>(Func<Task<T>> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var lease = AcquireLease(allowDrain: true);
        try
        {
            return await call().ConfigureAwait(false);
        }
        finally
        {
            lease.Dispose();
        }
    }

    internal GenerationLease AcquireLease(bool allowDrain = false) =>
        AcquireLeaseCore(allowDrain, operation: false);

    internal GenerationLease AcquireOperationLease() =>
        AcquireLeaseCore(allowDrain: false, operation: true);

    private GenerationLease AcquireLeaseCore(bool allowDrain, bool operation)
    {
        lock (_gate)
        {
            if (_retired || _disposeStarted || Volatile.Read(ref _disposedFlag) != 0)
                throw DisposedException();
            if (_draining && !allowDrain)
            {
                throw new ApiException(new ApiError(
                    ApiErrorCodes.DaemonBusy,
                    "The daemon is draining; new operation starts are refused until the drain ends."));
            }
            _leases++;
            if (operation)
                _activeOperations++;
            return new GenerationLease(this, operation);
        }
    }

    internal void ReleaseLease(bool operation = false)
    {
        var dispose = false;
        lock (_gate)
        {
            if (_leases <= 0)
                throw new InvalidOperationException("A generation lease was released more than once.");
            _leases--;
            if (operation)
            {
                if (_activeOperations <= 0)
                    throw new InvalidOperationException(
                        "An operation lease was released more than once.");
                _activeOperations--;
            }
            if (_retired && _leases == 0 && !_disposeStarted)
            {
                _disposeStarted = true;
                dispose = true;
            }
        }
        if (dispose)
            _ = DisposeCoreAsync();
    }

    /// <summary>Retires this generation: no new leases are accepted, new calls through its API
    /// are refused, and the generation is disposed immediately once no lease remains.</summary>
    internal void Retire()
    {
        var dispose = false;
        lock (_gate)
        {
            if (_retired)
                return;
            _retired = true;
            _api.Detach();
            // Retiring must drop the raw API graph too: its workflow dependencies capture the
            // generation's PluginHost/module services, which would otherwise keep the collectible
            // module assembly rooted even after PendingGeneration disposal.
            _rawApi = null;
            if (_leases == 0 && !_disposeStarted)
            {
                _disposeStarted = true;
                dispose = true;
            }
        }
        // Stop scheduling immediately on retirement even while leases keep the generation alive;
        // no new scheduled work may start against an old generation.
        _ = StopSchedulerAsync();
        if (dispose)
            _ = DisposeCoreAsync();
    }

    internal Task StopSchedulerAsync()
    {
        var scheduler = Interlocked.Exchange(ref _scheduler, null);
        if (scheduler is null)
            return _schedulerStop ?? Task.CompletedTask;
        return _schedulerStop ??= scheduler.StopAsync();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Retire();
        await Disposed.ConfigureAwait(false);
    }

    private async Task DisposeCoreAsync()
    {
        if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
            return;
        try
        {
            try
            {
                await StopSchedulerAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A scheduler stop failure must not keep the generation rooted.
            }
            _api.Detach();
            _rawApi = null;
            var generation = Interlocked.Exchange(ref _generation, null);
            if (generation is not null)
            {
                try
                {
                    await generation.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // A module deactivation failure must not keep the generation rooted.
                }
            }
        }
        finally
        {
            _disposed.TrySetResult();
        }
    }

    private static string TrustModeOf(ModuleTrustPolicy policy) =>
        policy.Mode.ToString().ToLowerInvariant();

    private static ObjectDisposedException DisposedException() =>
        new(nameof(HostGeneration));

    /// <summary>The typed application API view of one generation. Every operation-returning call
    /// binds a generation lease until the returned completion reaches its terminal state; every
    /// generation-owned query/plan/doctor/search/accounts/settings call binds a lease for the call
    /// duration so retirement cannot dispose/unload the generation while module code is running.
    /// <see cref="QueryOperationsAsync"/>/<see cref="GetOperationAsync"/>/
    /// <see cref="GetOperationOutcomeAsync{T}"/>/<see cref="WatchOperationAsync"/> and
    /// <see cref="WatchStateAsync"/> are backed only by the process-scoped coordinator/StateHub and
    /// therefore intentionally do not lease a generation; their streams never pin an old
    /// generation or execute module services.</summary>
    private sealed class LeasedApplicationApi : IApplicationApi, ISurfaceApi, ISurfaceInstallApi,
        ISurfaceFormApi, ISurfaceExchangeApi
    {
        private readonly HostGeneration _generation;
        private IApplicationApi? _inner;

        internal LeasedApplicationApi(HostGeneration generation, IApplicationApi inner)
        {
            _generation = generation;
            _inner = inner;
        }

        internal void Detach() => Volatile.Write(ref _inner, null);

        private IApplicationApi Inner =>
            Volatile.Read(ref _inner)
            ?? throw new ObjectDisposedException(nameof(HostGeneration));

        private Task<T> Call<T>(Func<IApplicationApi, Task<T>> invoke)
        {
            var inner = Inner;
            return _generation.TrackCall(() => invoke(inner));
        }

        // ---- ISurfaceApi ----
        public Task<ModuleSurface> EditSurfaceAsync(
            SurfaceEdit edit, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(edit);
            return Call(async inner =>
            {
                if (inner is not ISurfaceApi surfaces)
                {
                    throw new ApiException(new ApiError(
                        ApiErrorCodes.CapabilityUnavailable,
                        "Surface editing is not provided by this generation.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["capability"] = "surfaces",
                        }));
                }
                return await surfaces.EditSurfaceAsync(edit, ct).ConfigureAwait(false);
            });
        }

        // ---- ISurfaceInstallApi ----
        public Task<EffectPlanView> PlanSurfaceInstallAsync(
            SurfaceInstallRequest request, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return Call(async inner =>
            {
                if (inner is not ISurfaceInstallApi installs)
                    throw SurfaceInstallUnavailable();
                return await installs.PlanSurfaceInstallAsync(request, ct).ConfigureAwait(false);
            });
        }

        public Task<OperationHandle<bool>> InstallSurfacePackageAsync(
            SurfaceInstallRequest request,
            ConsentGrant consent,
            string? idempotencyKey = null,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(consent);
            return _generation.TrackOperation(() =>
            {
                if (Inner is not ISurfaceInstallApi installs)
                    throw SurfaceInstallUnavailable();
                return installs.InstallSurfacePackageAsync(
                    request, consent, idempotencyKey, ct);
            });
        }

        private static ApiException SurfaceInstallUnavailable() =>
            new(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "Surface package installation is not provided by this generation.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["capability"] = "surfaceInstall",
                }));

        // ---- ISurfaceFormApi ----
        public Task<EffectPlanView> PlanSurfaceFormAsync(
            SurfaceFormRequest request, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return Call(async inner =>
            {
                if (inner is not ISurfaceFormApi forms)
                    throw SurfaceFormUnavailable();
                return await forms.PlanSurfaceFormAsync(request, ct).ConfigureAwait(false);
            });
        }

        public Task<OperationHandle<bool>> SubmitSurfaceFormAsync(
            SurfaceFormRequest request,
            ConsentGrant consent,
            string? idempotencyKey = null,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(consent);
            return _generation.TrackOperation(() =>
            {
                if (Inner is not ISurfaceFormApi forms)
                    throw SurfaceFormUnavailable();
                return forms.SubmitSurfaceFormAsync(
                    request, consent, idempotencyKey, ct);
            });
        }

        private static ApiException SurfaceFormUnavailable() =>
            new(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "Surface forms are not provided by this generation.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["capability"] = "surfaceForm",
                }));

        // ---- ISurfaceExchangeApi ----
        public Task<SurfaceExchangeResult> ExchangeSurfaceAsync(
            SurfaceExchangeRequest request, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return Call(async inner =>
            {
                if (inner is not ISurfaceExchangeApi exchanges)
                    throw SurfaceExchangeUnavailable();
                return await exchanges.ExchangeSurfaceAsync(request, ct).ConfigureAwait(false);
            });
        }

        public Task<EffectPlanView> PlanSurfaceExchangeAsync(
            SurfaceExchangeRequest request, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return Call(async inner =>
            {
                if (inner is not ISurfaceExchangeApi exchanges)
                    throw SurfaceExchangeUnavailable();
                return await exchanges.PlanSurfaceExchangeAsync(request, ct).ConfigureAwait(false);
            });
        }

        public Task<SurfaceExchangeResult> SubmitSurfaceExchangeAsync(
            SurfaceExchangeRequest request,
            ConsentGrant consent,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(consent);
            return Call(async inner =>
            {
                if (inner is not ISurfaceExchangeApi exchanges)
                    throw SurfaceExchangeUnavailable();
                return await exchanges.SubmitSurfaceExchangeAsync(request, consent, ct)
                    .ConfigureAwait(false);
            });
        }

        private static ApiException SurfaceExchangeUnavailable() =>
            new(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "Private surface exchange is not provided by this generation.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["capability"] = "surfaceExchange",
                }));

        // ---- IOverviewApi ----
        public Task<OverviewSnapshot> GetOverviewAsync(
            OverviewQuery? query = null, CancellationToken ct = default) =>
            Call(inner => inner.GetOverviewAsync(query, ct));

        public Task<GameCard> GetGameAsync(string gameId, CancellationToken ct = default) =>
            Call(inner => inner.GetGameAsync(gameId, ct));

        public Task<DoctorReport> GetDoctorReportAsync(CancellationToken ct = default) =>
            Call(inner => inner.GetDoctorReportAsync(ct));

        // ---- IGamesApi ----
        public Task<Page<GameTarget>> QueryTargetsAsync(
            TargetsQuery query, CancellationToken ct = default) =>
            Call(inner => inner.QueryTargetsAsync(query, ct));

        public Task<GameTarget> GetTargetAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Call(inner => inner.GetTargetAsync(gameId, targetId, ct));

        public Task<EffectPlanView> PlanTargetSwitchAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Call(inner => inner.PlanTargetSwitchAsync(gameId, targetId, ct));

        public Task<OperationHandle<GameTarget>> SelectTargetAsync(
            TargetSelectCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.SelectTargetAsync(command, idempotencyKey, ct));

        public Task<OperationHandle<GameTarget>> CreateTargetAsync(
            GameTargetCreateCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.CreateTargetAsync(command, idempotencyKey, ct));

        public Task<OperationHandle<GameTarget>> DeleteTargetAsync(
            GameTargetDeleteCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.DeleteTargetAsync(command, idempotencyKey, ct));

        public Task<Page<GameTargetCheckpoint>> QueryCheckpointsAsync(
            CheckpointQuery query, CancellationToken ct = default) =>
            Call(inner => inner.QueryCheckpointsAsync(query, ct));

        public Task<OperationHandle<GameTargetCheckpoint>> CreateCheckpointAsync(
            CheckpointCreateCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.CreateCheckpointAsync(command, idempotencyKey, ct));

        public Task<OperationHandle<GameTargetCheckpointRestore>> RestoreCheckpointAsync(
            CheckpointRestoreCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.RestoreCheckpointAsync(command, idempotencyKey, ct));

        public Task<LaunchPlanView> PreviewLaunchAsync(
            LaunchCommand command, CancellationToken ct = default) =>
            Call(inner => inner.PreviewLaunchAsync(command, ct));

        public Task<OperationHandle<LaunchOutcome>> LaunchAsync(
            LaunchCommand command,
            ConsentGrant consent,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() =>
                Inner.LaunchAsync(command, consent, idempotencyKey, ct));

        // ---- IContentApi ----
        public Task<Page<ContentProfile>> QueryContentProfilesAsync(
            ContentProfilesQuery query, CancellationToken ct = default) =>
            Call(inner => inner.QueryContentProfilesAsync(query, ct));

        public Task<ContentProfile> GetContentProfileAsync(
            string gameId, string instanceId, CancellationToken ct = default) =>
            Call(inner => inner.GetContentProfileAsync(gameId, instanceId, ct));

        public Task<Page<ContentPackage>> SearchContentAsync(
            ContentSearchQuery query, CancellationToken ct = default) =>
            Call(inner => inner.SearchContentAsync(query, ct));

        public Task<ContentPlanView> PlanContentAsync(
            ContentPlanCommand command, CancellationToken ct = default) =>
            Call(inner => inner.PlanContentAsync(command, ct));

        public Task<OperationHandle<ContentApplyOutcome>> ApplyContentAsync(
            ContentApplyCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.ApplyContentAsync(command, idempotencyKey, ct));

        public Task<ContentProfile> SetContentEnabledAsync(
            ContentToggleCommand command, CancellationToken ct = default) =>
            Call(inner => inner.SetContentEnabledAsync(command, ct));

        public Task<ContentProfile> ReorderContentAsync(
            ContentOrderCommand command, CancellationToken ct = default) =>
            Call(inner => inner.ReorderContentAsync(command, ct));

        public Task<ContentProfile> SortContentAsync(
            ContentSortCommand command, CancellationToken ct = default) =>
            Call(inner => inner.SortContentAsync(command, ct));

        public Task<ContentDeploymentState> GetDeploymentStateAsync(
            DeploymentQuery query, CancellationToken ct = default) =>
            Call(inner => inner.GetDeploymentStateAsync(query, ct));

        public Task<ContentDeploymentPlanView> PlanDeploymentAsync(
            DeploymentQuery query, CancellationToken ct = default) =>
            Call(inner => inner.PlanDeploymentAsync(query, ct));

        public Task<OperationHandle<ContentDeploymentResult>> ApplyDeploymentAsync(
            DeploymentApplyCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.ApplyDeploymentAsync(command, idempotencyKey, ct));

        public Task<LauncherContentDeploymentVerification> VerifyDeploymentAsync(
            DeploymentQuery query, CancellationToken ct = default) =>
            Call(inner => inner.VerifyDeploymentAsync(query, ct));

        public Task<OperationHandle<ContentDeploymentIngestResult>> IngestDeploymentAsync(
            DeploymentIngestCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.IngestDeploymentAsync(command, idempotencyKey, ct));

        public Task<EffectPlanView> PlanDeploymentPurgeAsync(
            DeploymentPurgePlanQuery query, CancellationToken ct = default) =>
            Call(inner => inner.PlanDeploymentPurgeAsync(query, ct));

        public Task<OperationHandle<ContentDeploymentResult>> PurgeDeploymentAsync(
            DeploymentPurgeCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.PurgeDeploymentAsync(command, idempotencyKey, ct));

        public Task<Page<ContentPackGeneration>> QueryPackGenerationsAsync(
            PackQuery query, CancellationToken ct = default) =>
            Call(inner => inner.QueryPackGenerationsAsync(query, ct));

        public Task<ContentPackCheck> CheckPackAsync(
            PackCheckQuery query, CancellationToken ct = default) =>
            Call(inner => inner.CheckPackAsync(query, ct));

        public Task<EffectPlanView> PlanPackApplyAsync(
            PackApplyPlanQuery query, CancellationToken ct = default) =>
            Call(inner => inner.PlanPackApplyAsync(query, ct));

        public Task<OperationHandle<ContentPackResult>> ApplyPackAsync(
            PackApplyCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.ApplyPackAsync(command, idempotencyKey, ct));

        public Task<OperationHandle<ContentPackResult>> PinPackAsync(
            PackPinCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.PinPackAsync(command, idempotencyKey, ct));

        public Task<EffectPlanView> PlanPackRollbackAsync(
            PackRollbackPlanQuery query, CancellationToken ct = default) =>
            Call(inner => inner.PlanPackRollbackAsync(query, ct));

        public Task<OperationHandle<ContentPackResult>> RollbackPackAsync(
            PackRollbackCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() => Inner.RollbackPackAsync(command, idempotencyKey, ct));

        public Task<Page<ContentUpdateStatus>> QueryContentUpdatesAsync(
            ContentUpdatesQuery query, CancellationToken ct = default) =>
            Call(inner => inner.QueryContentUpdatesAsync(query, ct));

        public Task<EffectPlanView> PlanContentUpdateCheckAsync(
            ContentUpdateCheckQuery query, CancellationToken ct = default) =>
            Call(inner => inner.PlanContentUpdateCheckAsync(query, ct));

        public Task<OperationHandle<ContentUpdateCheckOutcome>> CheckContentUpdateAsync(
            ContentUpdateCheckCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() =>
                Inner.CheckContentUpdateAsync(command, idempotencyKey, ct));

        public Task<ContentUpdatePolicy> SetContentUpdatePolicyAsync(
            ContentUpdatePolicyCommand command, CancellationToken ct = default) =>
            Call(inner => inner.SetContentUpdatePolicyAsync(command, ct));

        public Task<EffectPlanView> PlanContentUpdateAsync(
            ContentUpdatePlanQuery query, CancellationToken ct = default) =>
            Call(inner => inner.PlanContentUpdateAsync(query, ct));

        public Task<OperationHandle<ContentUpdateResult>> ApplyContentUpdateAsync(
            ContentUpdateApplyCommand command,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() =>
                Inner.ApplyContentUpdateAsync(command, idempotencyKey, ct));

        // ---- IAccountsApi ----
        public Task<AccountsState> QueryAccountsAsync(
            AccountsQuery? query = null, CancellationToken ct = default) =>
            Call(inner => inner.QueryAccountsAsync(query, ct));

        public Task<Page<AccountBinding>> QueryAccountBindingsAsync(
            string? consumerId = null, PageRequest? page = null, CancellationToken ct = default) =>
            Call(inner => inner.QueryAccountBindingsAsync(consumerId, page, ct));

        public Task<AccountBinding> SetAccountBindingAsync(
            string consumerId,
            string accountId,
            ConsentGrant consent,
            CancellationToken ct = default) =>
            Call(inner => inner.SetAccountBindingAsync(consumerId, accountId, consent, ct));

        public Task<OperationHandle<AccountLoginOutcome>> StartLoginAsync(
            AccountLoginCommand command,
            ConsentGrant consent,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() =>
                Inner.StartLoginAsync(command, consent, idempotencyKey, ct));

        public Task<OperationHandle<AccountRefreshOutcome>> RefreshAccountAsync(
            string accountId,
            ConsentGrant consent,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() =>
                Inner.RefreshAccountAsync(accountId, consent, idempotencyKey, ct));

        public Task<OperationHandle<AccountRemoveOutcome>> RemoveAccountAsync(
            string accountId,
            ConsentGrant consent,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(() =>
                Inner.RemoveAccountAsync(accountId, consent, idempotencyKey, ct));

        // ---- IOperationsApi (process-scoped coordinator; no generation lease) ----
        public Task<Page<OperationSummary>> QueryOperationsAsync(
            OperationsQuery query, CancellationToken ct = default) =>
            Inner.QueryOperationsAsync(query, ct);

        public Task<OperationSummary?> GetOperationAsync(
            string operationId, CancellationToken ct = default) =>
            Inner.GetOperationAsync(operationId, ct);

        public Task<OperationOutcome<T>?> GetOperationOutcomeAsync<T>(
            string operationId, CancellationToken ct = default) =>
            Inner.GetOperationOutcomeAsync<T>(operationId, ct);

        public IAsyncEnumerable<OperationEvent> WatchOperationAsync(
            string operationId, long afterSequence, CancellationToken ct = default) =>
            Inner.WatchOperationAsync(operationId, afterSequence, ct);

        public Task<CancelResult> CancelOperationAsync(
            string operationId, CancellationToken ct = default) =>
            Inner.CancelOperationAsync(operationId, ct);

        public Task<PromptAnswerResult> AnswerPromptAsync(
            string operationId, PromptAnswer answer, CancellationToken ct = default) =>
            Inner.AnswerPromptAsync(operationId, answer, ct);

        // ---- ISettingsApi ----
        public Task<SettingsSnapshot> GetSettingsAsync(CancellationToken ct = default) =>
            Call(inner => inner.GetSettingsAsync(ct));

        public Task<SettingView> GetSettingAsync(string key, CancellationToken ct = default) =>
            Call(inner => inner.GetSettingAsync(key, ct));

        public Task<SettingView> SetSettingAsync(
            string key,
            string value,
            ConsentGrant consent,
            CancellationToken ct = default) =>
            Call(inner => inner.SetSettingAsync(key, value, consent, ct));

        public Task<LocalIdentity?> GetLocalIdentityAsync(CancellationToken ct = default) =>
            Call(inner => inner.GetLocalIdentityAsync(ct));

        public Task<LocalIdentity> RenameLocalIdentityAsync(
            string displayName,
            ConsentGrant consent,
            CancellationToken ct = default) =>
            Call(inner => inner.RenameLocalIdentityAsync(displayName, consent, ct));

        // ---- IModulesApi ----
        public Task<ModulesPage> QueryModulesAsync(
            ModulesQuery? query = null, CancellationToken ct = default) =>
            Call(inner => inner.QueryModulesAsync(query, ct));

        public Task<ModuleDetail> GetModuleAsync(
            string moduleId, CancellationToken ct = default) =>
            Call(inner => inner.GetModuleAsync(moduleId, ct));

        public Task<ModuleRegistryPage> QueryModuleRegistryAsync(
            ModuleRegistryQuery? query = null, CancellationToken ct = default) =>
            Call(inner => inner.QueryModuleRegistryAsync(query, ct));

        public Task<ApplicationInstallTriggerSnapshot> QueryApplicationInstallTriggersAsync(
            bool refresh = false, CancellationToken ct = default) =>
            Call(inner => inner.QueryApplicationInstallTriggersAsync(refresh, ct));

        public Task<ModuleInstallPlanView> PlanModuleInstallAsync(
            ModuleInstallRequest request, CancellationToken ct = default) =>
            Call(inner => inner.PlanModuleInstallAsync(request, ct));

        public Task<OperationHandle<ModuleInstallOutcome>> InstallModuleAsync(
            ModuleInstallRequest request,
            ConsentGrant consent,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(
                () => Inner.InstallModuleAsync(request, consent, idempotencyKey, ct));

        public Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedGrantAsync(
            string moduleId, CancellationToken ct = default) =>
            Call(inner => inner.PlanModuleUnsandboxedGrantAsync(moduleId, ct));

        public Task<OperationHandle<ModuleUnsandboxedOutcome>> GrantModuleUnsandboxedAsync(
            string moduleId,
            ConsentGrant consent,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(
                () => Inner.GrantModuleUnsandboxedAsync(moduleId, consent, idempotencyKey, ct));

        public Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedRevokeAsync(
            string moduleId, CancellationToken ct = default) =>
            Call(inner => inner.PlanModuleUnsandboxedRevokeAsync(moduleId, ct));

        public Task<OperationHandle<ModuleUnsandboxedOutcome>> RevokeModuleUnsandboxedAsync(
            string moduleId,
            ConsentGrant consent,
            string? idempotencyKey = null,
            CancellationToken ct = default) =>
            _generation.TrackOperation(
                () => Inner.RevokeModuleUnsandboxedAsync(moduleId, consent, idempotencyKey, ct));

        // ---- IDiagnosticsApi ----
        public Task<InstanceDiagnosticsReport> QueryInstanceDiagnosticsAsync(
            InstanceDiagnosticsQuery query, CancellationToken ct = default) =>
            Call(inner => inner.QueryInstanceDiagnosticsAsync(query, ct));

        public Task<InstanceDiagnosticsReport?> GetLastInstanceDiagnosticsAsync(
            string gameId, string instanceId, CancellationToken ct = default) =>
            Call(inner => inner.GetLastInstanceDiagnosticsAsync(gameId, instanceId, ct));

        public Task<InstanceLogTail> ReadInstanceLogAsync(
            InstanceLogQuery query, CancellationToken ct = default) =>
            Call(inner => inner.ReadInstanceLogAsync(query, ct));

        // ---- IApplicationApi (process-scoped StateHub stream; no generation lease) ----
        public IAsyncEnumerable<StateEvent> WatchStateAsync(
            StateCursor cursor, StateQuery? filter = null, CancellationToken ct = default) =>
            Inner.WatchStateAsync(cursor, filter, ct);
    }
}

/// <summary>One counted reference to a live generation. Disposing the lease releases the retain;
/// the old generation is deactivated and unloaded when its final lease is released.</summary>
internal sealed class GenerationLease : IDisposable, IAsyncDisposable
{
    private HostGeneration? _generation;
    private readonly bool _operation;

    internal GenerationLease(HostGeneration generation, bool operation = false)
    {
        _generation = generation;
        _operation = operation;
    }

    internal HostGeneration Generation =>
        Volatile.Read(ref _generation) ?? throw new ObjectDisposedException(nameof(GenerationLease));

    public void Dispose()
    {
        var generation = Interlocked.Exchange(ref _generation, null);
        generation?.ReleaseLease(_operation);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
