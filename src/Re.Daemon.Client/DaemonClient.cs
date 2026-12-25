using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Client;

/// <summary>Typed daemon client implementing <see cref="IApplicationApi"/>,
/// <see cref="ISurfaceApi"/>, <see cref="ISurfaceInstallApi"/>, <see cref="ISurfaceFormApi"/>,
/// <see cref="ISurfaceExchangeApi"/> and <see cref="IDaemonControl"/> over one lazily opened
/// multiplexed connection. Domain refusals surface as the sealed <see cref="ApiException"/> with
/// their stable error codes; transport failures map to <see cref="DaemonErrorCodes"/> values.
/// Operation starts generate one idempotency key per logical call and reuse it on retries.</summary>
public sealed partial class DaemonClient : IApplicationApi, ISurfaceApi, ISurfaceInstallApi,
    ISurfaceFormApi, ISurfaceExchangeApi, IDaemonControl, IAsyncDisposable
{
    private readonly DaemonClientOptions _options;
    private readonly DaemonConnectionManager _manager;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private int _ensureAttempted;
    private int _disposed;

    /// <summary>Creates a client over the endpoint paths and identity in <paramref name="options"/>.
    /// No connection is opened until the first call.</summary>
    public DaemonClient(DaemonClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        _options = options;
        var transport = options.Transport ?? new DaemonSocketTransport();
        _manager = new DaemonConnectionManager(options, transport, EnsureRunningAsync);
    }

    /// <summary>The endpoint path this client connects to.</summary>
    public string Endpoint => _options.Paths.Endpoint;

    /// <summary>Whether a catalog/epoch mismatch requires the consumer to refresh state before
    /// mutating.</summary>
    public bool RequiresResync => _manager.RequiresResync;

    /// <summary>Clears the catalog-mismatch resync guard after the consumer refreshed snapshots.
    /// This local compatibility method performs no daemon roundtrip; new callers should use
    /// <see cref="AcknowledgeResyncAsync(StateCursor, CancellationToken)"/> so the daemon validates
    /// the resume point.</summary>
    public void AcknowledgeResync() => _manager.AcknowledgeResync();

    /// <inheritdoc />
    public Task<AcknowledgeResyncReply> AcknowledgeResyncAsync(
        StateCursor cursor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        return _manager.AcknowledgeResyncAsync(cursor, ct);
    }

    /// <inheritdoc />
    public Task<AcknowledgeResyncReply> AcknowledgeResyncAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        return _manager.AcknowledgeResyncAsync(null, ct);
    }

    /// <summary>Closes the connection and fails pending calls and streams.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await _manager.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OverviewSnapshot> GetOverviewAsync(
        OverviewQuery? query = null, CancellationToken ct = default)
    {
        var reply = await CallAsync<OverviewReply>(
            new GetOverviewCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<GameCard> GetGameAsync(
        string gameId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        var reply = await CallAsync<GameReply>(
            new GetGameCall(gameId), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<ModuleSurface> EditSurfaceAsync(
        SurfaceEdit edit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var reply = await CallAsync<SurfaceReply>(
            new EditSurfaceCall(edit), retryable: false, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanSurfaceInstallAsync(
        SurfaceInstallRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reply = await CallAsync<EffectPlanReply>(
            new PlanSurfaceInstallCall(request), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<bool>> InstallSurfacePackageAsync(
        SurfaceInstallRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(consent);
        return StartOperationAsync<bool>(
            key => new InstallSurfacePackageCall(request, consent, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanSurfaceFormAsync(
        SurfaceFormRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reply = await CallAsync<EffectPlanReply>(
            new PlanSurfaceFormCall(request), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<bool>> SubmitSurfaceFormAsync(
        SurfaceFormRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(consent);
        return StartOperationAsync<bool>(
            key => new SubmitSurfaceFormCall(request, consent, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<SurfaceExchangeResult> ExchangeSurfaceAsync(
        SurfaceExchangeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reply = await CallAsync<SurfaceExchangeReply>(
            new ExchangeSurfaceCall(request), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Result;
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanSurfaceExchangeAsync(
        SurfaceExchangeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reply = await CallAsync<EffectPlanReply>(
            new PlanSurfaceExchangeCall(request), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public async Task<SurfaceExchangeResult> SubmitSurfaceExchangeAsync(
        SurfaceExchangeRequest request,
        ConsentGrant consent,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(consent);
        // A network-backed write (e.g. installing a collection) returns its final
        // outcome inline, not a handle. A unary timeout abandons the reply while the
        // daemon is still committing files. Wait for completion or caller cancellation.
        var transfer = consent.Granted is { } grants && grants.Contains(EffectKind.Network)
            && grants.Contains(EffectKind.Write);
        var reply = await CallAsync<SurfaceExchangeReply>(
            new SubmitSurfaceExchangeCall(request, consent), retryable: false,
            transfer ? null : _options.CallTimeout, ct).ConfigureAwait(false);
        return reply.Result;
    }

    /// <inheritdoc />
    public async Task<DoctorReport> GetDoctorReportAsync(CancellationToken ct = default)
    {
        var reply = await CallAsync<DoctorReportReply>(
            new GetDoctorReportCall(), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<InstanceDiagnosticsReport> QueryInstanceDiagnosticsAsync(
        InstanceDiagnosticsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<InstanceDiagnosticsReply>(
            new QueryInstanceDiagnosticsCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<InstanceDiagnosticsReport?> GetLastInstanceDiagnosticsAsync(
        string gameId, string instanceId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var reply = await CallAsync<LastInstanceDiagnosticsReply>(
            new GetLastInstanceDiagnosticsCall(gameId, instanceId),
            retryable: true,
            _options.CallTimeout,
            ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<InstanceLogTail> ReadInstanceLogAsync(
        InstanceLogQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<InstanceLogReply>(
            new ReadInstanceLogCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<Page<GameTarget>> QueryTargetsAsync(
        TargetsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<TargetsPageReply>(
            new QueryTargetsCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Page;
    }

    /// <inheritdoc />
    public async Task<GameTarget> GetTargetAsync(
        string gameId, string targetId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        var reply = await CallAsync<TargetReply>(
            new GetTargetCall(gameId, targetId), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanTargetSwitchAsync(
        string gameId, string targetId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        var reply = await CallAsync<EffectPlanReply>(
            new PlanTargetSwitchCall(gameId, targetId), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<GameTarget>> SelectTargetAsync(
        TargetSelectCommand command, string? idempotencyKey = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<GameTarget>(
            key => new SelectTargetCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public Task<OperationHandle<GameTarget>> CreateTargetAsync(
        GameTargetCreateCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<GameTarget>(
            key => new CreateTargetCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public Task<OperationHandle<GameTarget>> DeleteTargetAsync(
        GameTargetDeleteCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<GameTarget>(
            key => new DeleteTargetCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<Page<GameTargetCheckpoint>> QueryCheckpointsAsync(
        CheckpointQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<CheckpointsPageReply>(
            new QueryCheckpointsCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Page;
    }

    /// <inheritdoc />
    public Task<OperationHandle<GameTargetCheckpoint>> CreateCheckpointAsync(
        CheckpointCreateCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<GameTargetCheckpoint>(
            key => new CreateCheckpointCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public Task<OperationHandle<GameTargetCheckpointRestore>> RestoreCheckpointAsync(
        CheckpointRestoreCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<GameTargetCheckpointRestore>(
            key => new RestoreCheckpointCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<LaunchPlanView> PreviewLaunchAsync(
        LaunchCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var reply = await CallAsync<LaunchPlanReply>(
            new PreviewLaunchCall(command), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<LaunchOutcome>> LaunchAsync(
        LaunchCommand command,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(consent);
        return StartOperationAsync<LaunchOutcome>(
            key => new LaunchCall(command, consent, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<Page<ContentProfile>> QueryContentProfilesAsync(
        ContentProfilesQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<ContentProfilesPageReply>(
            new QueryContentProfilesCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Page;
    }

    /// <inheritdoc />
    public async Task<ContentProfile> GetContentProfileAsync(
        string gameId, string instanceId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var reply = await CallAsync<ContentProfileReply>(
            new GetContentProfileCall(gameId, instanceId),
            retryable: true,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<Page<ContentPackage>> SearchContentAsync(
        ContentSearchQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<ContentSearchPageReply>(
            new SearchContentCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Page;
    }

    /// <inheritdoc />
    public async Task<ContentPlanView> PlanContentAsync(
        ContentPlanCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var reply = await CallAsync<ContentPlanReply>(
            new PlanContentCall(command), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ContentApplyOutcome>> ApplyContentAsync(
        ContentApplyCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<ContentApplyOutcome>(
            key => new ApplyContentCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<ContentProfile> SetContentEnabledAsync(
        ContentToggleCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var reply = await CallAsync<ContentProfileReply>(
            new SetContentEnabledCall(command), retryable: false, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<ContentProfile> ReorderContentAsync(
        ContentOrderCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var reply = await CallAsync<ContentProfileReply>(
            new ReorderContentCall(command), retryable: false, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<ContentProfile> SortContentAsync(
        ContentSortCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var reply = await CallAsync<ContentProfileReply>(
            new SortContentCall(command), retryable: false, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentState> GetDeploymentStateAsync(
        DeploymentQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<DeploymentStateReply>(
            new GetDeploymentStateCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentPlanView> PlanDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<DeploymentPlanReply>(
            new PlanDeploymentCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ContentDeploymentResult>> ApplyDeploymentAsync(
        DeploymentApplyCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<ContentDeploymentResult>(
            key => new ApplyDeploymentCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<LauncherContentDeploymentVerification> VerifyDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<DeploymentVerificationReply>(
            new VerifyDeploymentCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ContentDeploymentIngestResult>> IngestDeploymentAsync(
        DeploymentIngestCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<ContentDeploymentIngestResult>(
            key => new IngestDeploymentCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanDeploymentPurgeAsync(
        DeploymentPurgePlanQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<EffectPlanReply>(
            new PlanDeploymentPurgeCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ContentDeploymentResult>> PurgeDeploymentAsync(
        DeploymentPurgeCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<ContentDeploymentResult>(
            key => new PurgeDeploymentCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<Page<ContentPackGeneration>> QueryPackGenerationsAsync(
        PackQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<PackGenerationsPageReply>(
            new QueryPackGenerationsCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Page;
    }

    /// <inheritdoc />
    public async Task<ContentPackCheck> CheckPackAsync(
        PackCheckQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<PackCheckReply>(
            new CheckPackCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanPackApplyAsync(
        PackApplyPlanQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<EffectPlanReply>(
            new PlanPackApplyCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ContentPackResult>> ApplyPackAsync(
        PackApplyCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<ContentPackResult>(
            key => new ApplyPackCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public Task<OperationHandle<ContentPackResult>> PinPackAsync(
        PackPinCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<ContentPackResult>(
            key => new PinPackCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanPackRollbackAsync(
        PackRollbackPlanQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<EffectPlanReply>(
            new PlanPackRollbackCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ContentPackResult>> RollbackPackAsync(
        PackRollbackCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<ContentPackResult>(
            key => new RollbackPackCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<Page<ContentUpdateStatus>> QueryContentUpdatesAsync(
        ContentUpdatesQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<ContentUpdatesPageReply>(
            new QueryContentUpdatesCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Page;
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanContentUpdateCheckAsync(
        ContentUpdateCheckQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<EffectPlanReply>(
            new PlanContentUpdateCheckCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ContentUpdateCheckOutcome>> CheckContentUpdateAsync(
        ContentUpdateCheckCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<ContentUpdateCheckOutcome>(
            key => new CheckContentUpdateCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<ContentUpdatePolicy> SetContentUpdatePolicyAsync(
        ContentUpdatePolicyCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var reply = await CallAsync<ContentUpdatePolicyReply>(
            new SetContentUpdatePolicyCall(command),
            retryable: false,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<EffectPlanView> PlanContentUpdateAsync(
        ContentUpdatePlanQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<EffectPlanReply>(
            new PlanContentUpdateCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ContentUpdateResult>> ApplyContentUpdateAsync(
        ContentUpdateApplyCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return StartOperationAsync<ContentUpdateResult>(
            key => new ApplyContentUpdateCall(command, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<AccountsState> QueryAccountsAsync(
        AccountsQuery? query = null, CancellationToken ct = default)
    {
        var reply = await CallAsync<AccountsReply>(
            new QueryAccountsCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<Page<AccountBinding>> QueryAccountBindingsAsync(
        string? consumerId = null, PageRequest? page = null, CancellationToken ct = default)
    {
        var reply = await CallAsync<AccountBindingsPageReply>(
            new QueryAccountBindingsCall(consumerId, page),
            retryable: true,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        return reply.Page;
    }

    /// <inheritdoc />
    public async Task<AccountBinding> SetAccountBindingAsync(
        string consumerId,
        string accountId,
        ConsentGrant consent,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(consent);
        var reply = await CallAsync<AccountBindingReply>(
            new SetAccountBindingCall(consumerId, accountId, consent),
            retryable: false,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public Task<OperationHandle<AccountLoginOutcome>> StartLoginAsync(
        AccountLoginCommand command,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(consent);
        return StartOperationAsync<AccountLoginOutcome>(
            key => new StartLoginCall(command, consent, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public Task<OperationHandle<AccountRefreshOutcome>> RefreshAccountAsync(
        string accountId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(consent);
        return StartOperationAsync<AccountRefreshOutcome>(
            key => new RefreshAccountCall(accountId, consent, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public Task<OperationHandle<AccountRemoveOutcome>> RemoveAccountAsync(
        string accountId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(consent);
        return StartOperationAsync<AccountRemoveOutcome>(
            key => new RemoveAccountCall(accountId, consent, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<Page<OperationSummary>> QueryOperationsAsync(
        OperationsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var reply = await CallAsync<OperationsPageReply>(
            new QueryOperationsCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Page;
    }

    /// <inheritdoc />
    public async Task<OperationSummary?> GetOperationAsync(
        string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        var reply = await CallAsync<OperationSummaryReply>(
            new GetOperationCall(operationId), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<CancelResult> CancelOperationAsync(
        string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        var reply = await CallAsync<CancelReply>(
            new CancelOperationCall(operationId),
            retryable: false,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        return reply.Result;
    }

    /// <inheritdoc />
    public async Task<PromptAnswerResult> AnswerPromptAsync(
        string operationId, PromptAnswer answer, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(answer);
        var reply = await CallAsync<PromptAnswerReply>(
            new AnswerPromptCall(operationId, answer),
            retryable: false,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        return reply.Result;
    }

    /// <inheritdoc />
    public async Task<SettingsSnapshot> GetSettingsAsync(CancellationToken ct = default)
    {
        var reply = await CallAsync<SettingsReply>(
            new GetSettingsCall(), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<SettingView> GetSettingAsync(
        string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var reply = await CallAsync<SettingReply>(
            new GetSettingCall(key), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<SettingView> SetSettingAsync(
        string key,
        string value,
        ConsentGrant consent,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(consent);
        var reply = await CallAsync<SettingReply>(
            new SetSettingCall(key, value, consent), retryable: false, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<LocalIdentity?> GetLocalIdentityAsync(CancellationToken ct = default)
    {
        var reply = await CallAsync<LocalIdentityReply>(
            new GetLocalIdentityCall(), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<LocalIdentity> RenameLocalIdentityAsync(
        string displayName,
        ConsentGrant consent,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(consent);
        var reply = await CallAsync<LocalIdentityReply>(
            new RenameLocalIdentityCall(displayName, consent),
            retryable: false,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        return reply.Value
            ?? throw DaemonErrors.From(new ApiError(
                DaemonErrorCodes.ProtocolMismatch,
                "The daemon returned no local identity after a rename."));
    }

    /// <inheritdoc />
    public async Task<ModulesPage> QueryModulesAsync(
        ModulesQuery? query = null, CancellationToken ct = default)
    {
        var reply = await CallAsync<ModulesReply>(
            new QueryModulesCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<ModuleDetail> GetModuleAsync(
        string moduleId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        var reply = await CallAsync<ModuleDetailReply>(
            new GetModuleCall(moduleId), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<ModuleRegistryPage> QueryModuleRegistryAsync(
        ModuleRegistryQuery? query = null, CancellationToken ct = default)
    {
        var reply = await CallAsync<ModuleRegistryReply>(
            new QueryModuleRegistryCall(query), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public async Task<ModuleInstallPlanView> PlanModuleInstallAsync(
        ModuleInstallRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reply = await CallAsync<ModuleInstallPlanReply>(
            new PlanModuleInstallCall(request), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public async Task<ApplicationInstallTriggerSnapshot> QueryApplicationInstallTriggersAsync(
        bool refresh = false, CancellationToken ct = default)
    {
        var reply = await CallAsync<ApplicationInstallTriggersReply>(
            new QueryApplicationInstallTriggersCall(refresh),
            retryable: true,
            _options.CallTimeout,
            ct).ConfigureAwait(false);
        return reply.Value;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ModuleInstallOutcome>> InstallModuleAsync(
        ModuleInstallRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(consent);
        return StartOperationAsync<ModuleInstallOutcome>(
            key => new InstallModuleCall(request, consent, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedGrantAsync(
        string moduleId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        var reply = await CallAsync<ModuleUnsandboxedPlanReply>(
            new PlanModuleUnsandboxedGrantCall(moduleId), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ModuleUnsandboxedOutcome>> GrantModuleUnsandboxedAsync(
        string moduleId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentNullException.ThrowIfNull(consent);
        return StartOperationAsync<ModuleUnsandboxedOutcome>(
            key => new GrantModuleUnsandboxedCall(moduleId, consent, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async Task<ModuleUnsandboxedPlanView> PlanModuleUnsandboxedRevokeAsync(
        string moduleId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        var reply = await CallAsync<ModuleUnsandboxedPlanReply>(
            new PlanModuleUnsandboxedRevokeCall(moduleId), retryable: true, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        return reply.Plan;
    }

    /// <inheritdoc />
    public Task<OperationHandle<ModuleUnsandboxedOutcome>> RevokeModuleUnsandboxedAsync(
        string moduleId,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentNullException.ThrowIfNull(consent);
        return StartOperationAsync<ModuleUnsandboxedOutcome>(
            key => new RevokeModuleUnsandboxedCall(moduleId, consent, key), idempotencyKey, ct);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<StateEvent> WatchStateAsync(
        StateCursor cursor,
        StateQuery? filter = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var current = cursor;
        var synthetic = new ConcurrentQueue<ResyncRequiredEvent>();
        using var registration = _manager.RegisterStateWatcher(evt => synthetic.Enqueue(evt));
        var consecutiveLosses = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            while (synthetic.TryDequeue(out var resync))
            {
                _manager.ObserveStateEvent(resync);
                current = UpdateCursor(current, resync);
                yield return resync;
            }
            var slot = new StateStreamSlot();
            DaemonStreamHandle handle;
            try
            {
                handle = await _manager.OpenStateStreamAsync(current, filter, slot, ct)
                    .ConfigureAwait(false);
            }
            catch (ApiException exception) when (
                IsWatchReconnectError(exception) && !ct.IsCancellationRequested)
            {
                consecutiveLosses++;
                if (consecutiveLosses > _options.ReconnectAttempts)
                    throw;
                await DelayReconnectAsync(consecutiveLosses, ct).ConfigureAwait(false);
                continue;
            }
            while (synthetic.TryDequeue(out var resyncDuringOpen))
            {
                _manager.ObserveStateEvent(resyncDuringOpen);
                current = UpdateCursor(current, resyncDuringOpen);
                yield return resyncDuringOpen;
            }
            var reopen = false;
            var enumerator = slot.ReadAllAsync(ct).GetAsyncEnumerator(ct);
            try
            {
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (ApiException exception) when (
                        IsWatchReconnectError(exception) && !ct.IsCancellationRequested)
                    {
                        consecutiveLosses++;
                        if (consecutiveLosses > _options.ReconnectAttempts)
                            throw;
                        reopen = true;
                        break;
                    }
                    if (!moved)
                        yield break;
                    consecutiveLosses = 0;
                    var evt = enumerator.Current;
                    _manager.ObserveStateEvent(evt);
                    current = UpdateCursor(current, evt);
                    yield return evt;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
                await handle.DisposeAsync().ConfigureAwait(false);
            }
            if (!reopen)
                yield break;
            await DelayReconnectAsync(consecutiveLosses, ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<DaemonClientStatus> GetStatusAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        var record = DaemonPidFile.Read(_options.Paths.PidFile);
        var pid = record?.Pid;
        var pidAlive = record is not null && DaemonPidFile.IsLive(record);
        var opened = await _manager.TryOpenTemporaryAsync(ct).ConfigureAwait(false);
        if (opened.Connection is not { } connection)
        {
            return new DaemonClientStatus(
                opened.Connected,
                pid,
                pidAlive,
                _options.Paths.Endpoint,
                null,
                opened.Connected ? opened.Failure?.Error.Error.Code : null);
        }
        try
        {
            var reply = await connection.CallAsync(new StatusCall(), _options.CallTimeout, ct)
                .ConfigureAwait(false);
            if (reply is not StatusReply status)
            {
                return new DaemonClientStatus(
                    true, pid, pidAlive, _options.Paths.Endpoint, null,
                    DaemonErrorCodes.ProtocolMismatch);
            }
            return new DaemonClientStatus(
                true, pid, pidAlive, _options.Paths.Endpoint, status.Status, null);
        }
        catch (ApiException exception)
        {
            return new DaemonClientStatus(
                true, pid, pidAlive, _options.Paths.Endpoint, null, exception.Error.Code);
        }
        finally
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<DaemonLifecycle> StartAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        var probe = await ProbeAsync(ct).ConfigureAwait(false);
        if (probe.Ready)
            return DaemonLifecycle.AlreadyRunning;
        if (probe.IncompatibleReason is not null)
            return DaemonLifecycle.RestartRequired;
        await _startGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            probe = await ProbeAsync(ct).ConfigureAwait(false);
            if (probe.Ready)
                return DaemonLifecycle.AlreadyRunning;
            if (probe.IncompatibleReason is not null)
                return DaemonLifecycle.RestartRequired;
            return await SpawnAndWaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<DaemonLifecycle> StopAsync(
        int graceSeconds = 10,
        bool cancelActive = false,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (graceSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(graceSeconds));
        ct.ThrowIfCancellationRequested();
        var opened = await _manager.TryOpenTemporaryAsync(ct).ConfigureAwait(false);
        if (opened.Connection is { } connection)
        {
            try
            {
                DaemonReply reply;
                try
                {
                    reply = await connection.CallAsync(
                        new StopCall(graceSeconds, cancelActive), _options.CallTimeout, ct)
                        .ConfigureAwait(false);
                }
                catch (ApiException exception) when (
                    exception.Error.Code == DaemonErrorCodes.ConnectionClosed)
                {
                    return await WaitForStopAsync(ct).ConfigureAwait(false);
                }
                if (reply is StopReply { Accepted: true })
                    return await WaitForStopAsync(ct).ConfigureAwait(false);
                return await FallbackSignalAsync(ct, requirePidForRestart: true)
                    .ConfigureAwait(false);
            }
            finally
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        if (opened.Connected)
            return await FallbackSignalAsync(ct, requirePidForRestart: true).ConfigureAwait(false);
        return await FallbackSignalAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<DaemonLifecycle> EnsureRunningAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        var probe = await ProbeAsync(ct).ConfigureAwait(false);
        if (probe.Ready)
            return DaemonLifecycle.AlreadyRunning;
        if (probe.IncompatibleReason is not null)
            return DaemonLifecycle.RestartRequired;
        await _startGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            probe = await ProbeAsync(ct).ConfigureAwait(false);
            if (probe.Ready)
                return DaemonLifecycle.AlreadyRunning;
            if (probe.IncompatibleReason is not null)
                return DaemonLifecycle.RestartRequired;
            if (Volatile.Read(ref _ensureAttempted) != 0)
                return DaemonLifecycle.NotRunning;
            if (_options.Launcher is null)
                throw new InvalidOperationException(
                    "No daemon process launcher is configured.");
            Interlocked.Exchange(ref _ensureAttempted, 1);
            return await SpawnAndWaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> DrainForUpdateAsync(
        TimeSpan timeout, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (timeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        var seconds = (int)Math.Min(int.MaxValue, Math.Ceiling(timeout.TotalSeconds));
        TimeSpan? callTimeout = null;
        if (IsFinite(_options.CallTimeout) && IsFinite(timeout))
        {
            var headroom = TimeSpan.MaxValue - _options.CallTimeout;
            callTimeout = timeout > headroom
                ? TimeSpan.MaxValue
                : timeout + _options.CallTimeout;
        }
        var reply = await CallAsync(
            new DrainCall(seconds), retryable: false, callTimeout, ct).ConfigureAwait(false);
        return reply is DrainReply drain && drain.Drained;
    }

    /// <inheritdoc />
    public async Task CancelDrainAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        _ = await CallAsync<ControlOkReply>(
            new CancelDrainCall(), retryable: false, _options.CallTimeout, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ReloadReply> ReloadAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        var reply = await CallAsync<ReloadReply>(
            new ReloadCall(), retryable: false, _options.CallTimeout, ct)
            .ConfigureAwait(false);
        _manager.ObserveReload(reply);
        return reply;
    }

    internal static string ResolveIdempotencyKey(string? supplied) =>
        string.IsNullOrWhiteSpace(supplied)
            ? "act_" + Guid.NewGuid().ToString("N")
            : supplied.Trim();

    private async Task<OperationHandle<T>> StartOperationAsync<T>(
        Func<string, DaemonCall> buildCall,
        string? idempotencyKey,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(buildCall);
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        var key = ResolveIdempotencyKey(idempotencyKey);
        var call = buildCall(key);
        var reply = await CallAsync<OperationStartedReply>(
            call, retryable: true, _options.CallTimeout, ct).ConfigureAwait(false);
        return CreateHandle<T>(reply.OperationId, reply.AlreadyRunning);
    }

    private async Task<DaemonReply> CallAsync(
        DaemonCall call,
        bool retryable,
        TimeSpan? timeout,
        CancellationToken ct)
    {
        ThrowIfDisposed();
        return await _manager.CallAsync(call, retryable, timeout, ct).ConfigureAwait(false);
    }

    private async Task<TReply> CallAsync<TReply>(
        DaemonCall call,
        bool retryable,
        TimeSpan? timeout,
        CancellationToken ct)
        where TReply : DaemonReply
    {
        var reply = await CallAsync(call, retryable, timeout, ct).ConfigureAwait(false);
        if (reply is TReply typed)
            return typed;
        throw DaemonErrors.ProtocolMismatch(
            $"The daemon replied with {reply.GetType().Name} instead of {typeof(TReply).Name}.");
    }

    private async Task<DaemonProbe> ProbeAsync(CancellationToken ct)
    {
        var opened = await _manager.TryOpenTemporaryAsync(ct).ConfigureAwait(false);
        if (opened.Connection is { } connection)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            return new DaemonProbe(true, null);
        }
        return new DaemonProbe(
            false, opened.Connected ? opened.Failure?.Error.Error.Code : null);
    }

    private async Task<DaemonLifecycle> SpawnAndWaitAsync(CancellationToken ct)
    {
        if (_options.Launcher is null)
            throw new InvalidOperationException("No daemon process launcher is configured.");
        await _options.Launcher.StartAsync(ct).ConfigureAwait(false);
        return await WaitForReadyAsync(ct).ConfigureAwait(false);
    }

    private async Task<DaemonLifecycle> WaitForReadyAsync(CancellationToken ct)
    {
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (IsFinite(_options.AutoStartTimeout))
            deadlineCts.CancelAfter(_options.AutoStartTimeout);
        while (true)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var probe = await ProbeAsync(deadlineCts.Token).ConfigureAwait(false);
                if (probe.Ready)
                    return DaemonLifecycle.Started;
                if (probe.IncompatibleReason is not null)
                    return DaemonLifecycle.RestartRequired;
                await Task.Delay(50, deadlineCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return DaemonLifecycle.StartTimedOut;
            }
        }
    }

    private async Task<DaemonLifecycle> WaitForStopAsync(CancellationToken ct)
    {
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (IsFinite(_options.AutoStartTimeout))
            deadlineCts.CancelAfter(_options.AutoStartTimeout);
        while (true)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var opened = await _manager.TryOpenTemporaryAsync(deadlineCts.Token)
                    .ConfigureAwait(false);
                if (opened.Connection is { } connection)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }
                else if (!opened.Connected)
                {
                    return DaemonLifecycle.Stopped;
                }
                await Task.Delay(50, deadlineCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                break;
            }
        }
        return await FallbackSignalAsync(ct, requirePidForRestart: true)
            .ConfigureAwait(false);
    }

    private async Task<DaemonLifecycle> FallbackSignalAsync(
        CancellationToken ct, bool requirePidForRestart = false)
    {
        var record = DaemonPidFile.Read(_options.Paths.PidFile);
        if (record is null)
        {
            return requirePidForRestart
                ? DaemonLifecycle.RestartRequired
                : DaemonLifecycle.NotRunning;
        }
        if (!DaemonPidFile.Matches(record))
            return DaemonLifecycle.StalePid;
        if (!DaemonPidFile.RequestStop(record))
            return DaemonLifecycle.StalePid;
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (IsFinite(_options.AutoStartTimeout))
            deadlineCts.CancelAfter(_options.AutoStartTimeout);
        while (true)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                if (!DaemonPidFile.Matches(record))
                    return DaemonLifecycle.Signalled;
                await Task.Delay(50, deadlineCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                break;
            }
        }
        DaemonPidFile.KillVerified(record);
        return DaemonLifecycle.Signalled;
    }

    private static StateCursor UpdateCursor(StateCursor cursor, StateEvent evt)
    {
        var epoch = evt.DaemonEpoch ?? cursor.DaemonEpoch;
        var epochChanged = !string.Equals(epoch, cursor.DaemonEpoch, StringComparison.Ordinal);
        // A fresh daemon StateHub starts from a new revision sequence; keeping the old higher
        // revision across an epoch change would send an ahead-of-host cursor on the next reconnect.
        var revision = epochChanged ? evt.Revision : Math.Max(cursor.Revision, evt.Revision);
        var generation = evt switch
        {
            CatalogChangedEvent catalog => catalog.CatalogGeneration,
            ResyncRequiredEvent { CatalogGeneration: { } resyncCatalog } => resyncCatalog,
            _ => cursor.CatalogGeneration,
        };
        return new StateCursor(revision, generation, epoch);
    }

    private static bool IsFinite(TimeSpan timeout) =>
        timeout > TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan;

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(DaemonClient));
    }

    private static void ValidateOptions(DaemonClientOptions options)
    {
        if (options.Paths is null)
            throw new ArgumentException("Daemon endpoint paths are required.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.ClientId))
            throw new ArgumentException("ClientId is required.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.ClientVersion))
            throw new ArgumentException("ClientVersion is required.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.ModuleContractVersion))
            throw new ArgumentException("ModuleContractVersion is required.", nameof(options));
        if (options.ConnectTimeout <= TimeSpan.Zero
            && options.ConnectTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentException("ConnectTimeout must be positive.", nameof(options));
        }
        if (options.HandshakeTimeout <= TimeSpan.Zero
            && options.HandshakeTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentException("HandshakeTimeout must be positive.", nameof(options));
        }
        if (options.CallTimeout <= TimeSpan.Zero
            && options.CallTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentException("CallTimeout must be positive.", nameof(options));
        }
        if (options.AutoStartTimeout <= TimeSpan.Zero
            && options.AutoStartTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentException("AutoStartTimeout must be positive.", nameof(options));
        }
        if (options.ReconnectAttempts < 0)
            throw new ArgumentException("ReconnectAttempts must not be negative.", nameof(options));
        if (options.ReconnectBaseDelay <= TimeSpan.Zero)
            throw new ArgumentException("ReconnectBaseDelay must be positive.", nameof(options));
        if (options.ReconnectMaxDelay < options.ReconnectBaseDelay)
        {
            throw new ArgumentException(
                "ReconnectMaxDelay must not be less than ReconnectBaseDelay.", nameof(options));
        }
        if (options.AutoStart && options.Launcher is null)
        {
            throw new ArgumentException(
                "AutoStart requires a daemon process launcher.", nameof(options));
        }
    }

    private readonly record struct DaemonProbe(bool Ready, string? IncompatibleReason);
}
