using System.Runtime.CompilerServices;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules.Management;
using Re.Product;
using Re.Product.Api;

namespace Re.Cli.Tests;

/// <summary>Module-management notifier fake recording how many reloads were requested.</summary>
internal sealed class FakeDaemonReloadNotifier(Func<CancellationToken, Task<bool>>? handler = null)
    : IDaemonReloadNotifier
{
    public int Calls { get; private set; }

    public Func<CancellationToken, Task<bool>> Handler { get; set; } =
        handler ?? (_ => Task.FromResult(true));

    public Task<bool> RequestReloadAsync(CancellationToken ct)
    {
        Calls++;
        return Handler(ct);
    }
}

/// <summary>Typed daemon control fake shared by the CLI daemon and update tests. Lifecycle and
/// drain outcomes are configurable; every call is recorded so ordering can be asserted.</summary>
internal sealed class FakeDaemonControl : IDaemonControl
{
    public DaemonClientStatus Status { get; set; } =
        new(false, null, false, "/tmp/rook-test/daemon.sock");

    public DaemonLifecycle StartResult { get; set; } = DaemonLifecycle.Started;

    public DaemonLifecycle StopResult { get; set; } = DaemonLifecycle.Stopped;

    public bool DrainResult { get; set; } = true;

    public Exception? DrainException { get; set; }

    public Exception? StopException { get; set; }

    public Exception? StartException { get; set; }

    public Exception? ReloadException { get; set; }

    public Exception? CancelDrainException { get; set; }

    public DaemonClientStatus? StatusAfterStart { get; set; }

    public DaemonClientStatus? StatusAfterStop { get; set; }

    public List<string> Calls { get; } = [];

    public List<int> StopGraceSeconds { get; } = [];

    public List<bool> StopCancelActive { get; } = [];

    public List<TimeSpan> DrainTimeouts { get; } = [];

    public List<bool> CancelDrainTokenWasCanceled { get; } = [];

    public Task<DaemonClientStatus> GetStatusAsync(CancellationToken ct = default)
    {
        Calls.Add("status");
        return Task.FromResult(Status);
    }

    public Task<DaemonLifecycle> StartAsync(CancellationToken ct = default)
    {
        Calls.Add("start");
        if (StartException is not null)
            throw StartException;
        if (StatusAfterStart is not null)
            Status = StatusAfterStart;
        return Task.FromResult(StartResult);
    }

    public Task<DaemonLifecycle> StopAsync(
        int graceSeconds = 10, bool cancelActive = false, CancellationToken ct = default)
    {
        Calls.Add("stop");
        StopGraceSeconds.Add(graceSeconds);
        StopCancelActive.Add(cancelActive);
        if (StopException is not null)
            throw StopException;
        if (StatusAfterStop is not null)
            Status = StatusAfterStop;
        return Task.FromResult(StopResult);
    }

    public Task<DaemonLifecycle> EnsureRunningAsync(CancellationToken ct = default)
    {
        Calls.Add("ensure-running");
        return StartAsync(ct);
    }

    public Task<bool> DrainForUpdateAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        Calls.Add("drain");
        DrainTimeouts.Add(timeout);
        if (DrainException is not null)
            throw DrainException;
        return Task.FromResult(DrainResult);
    }

    public Task CancelDrainAsync(CancellationToken ct = default)
    {
        Calls.Add("cancel-drain");
        CancelDrainTokenWasCanceled.Add(ct.IsCancellationRequested);
        if (CancelDrainException is not null)
            throw CancelDrainException;
        return Task.CompletedTask;
    }

    public Task<ReloadReply> ReloadAsync(CancellationToken ct = default)
    {
        Calls.Add("reload");
        if (ReloadException is not null)
            throw ReloadException;
        return Task.FromResult(new ReloadReply(
            "gen-next", "digest-next", "permissive", "4", []));
    }
}

/// <summary>Typed application API fake for the daemon presenter and example tests. Only the
/// operation query/watch/cancel methods are exercised; every other API member is deliberately
/// unsupported so a presenter accidentally reaching them fails loudly.</summary>
internal sealed class FakeApplicationApi : IApplicationApi
{
    public Func<OperationsQuery, CancellationToken, Task<Page<OperationSummary>>>? OnQueryOperations
    {
        get;
        set;
    }

    public Func<string, CancellationToken, Task<OperationSummary?>>? OnGetOperation { get; set; }

    public Func<string, long, CancellationToken, IAsyncEnumerable<OperationEvent>>? OnWatchOperation
    {
        get;
        set;
    }

    public Func<string, CancellationToken, Task<CancelResult>>? OnCancelOperation { get; set; }

    public List<OperationsQuery> OperationQueries { get; } = [];

    public List<string> CancelledOperations { get; } = [];

    public Page<OperationSummary> OperationPage { get; set; } =
        new([], null, "gen", 0, "epoch");

    public OperationSummary? Operation { get; set; }

    public CancelResult CancelResult { get; set; } = new(true);

    public Task<Page<OperationSummary>> QueryOperationsAsync(
        OperationsQuery query, CancellationToken ct = default)
    {
        OperationQueries.Add(query);
        return OnQueryOperations is { } handler
            ? handler(query, ct)
            : Task.FromResult(OperationPage);
    }

    public Task<OperationSummary?> GetOperationAsync(
        string operationId, CancellationToken ct = default) =>
        OnGetOperation is { } handler
            ? handler(operationId, ct)
            : Task.FromResult(Operation);

    public IAsyncEnumerable<OperationEvent> WatchOperationAsync(
        string operationId, long afterSequence, CancellationToken ct = default) =>
        OnWatchOperation is { } handler
            ? handler(operationId, afterSequence, ct)
            : EmptyEvents(ct);

    public Task<CancelResult> CancelOperationAsync(
        string operationId, CancellationToken ct = default)
    {
        CancelledOperations.Add(operationId);
        return OnCancelOperation is { } handler
            ? handler(operationId, ct)
            : Task.FromResult(CancelResult);
    }

    public Task<PromptAnswerResult> AnswerPromptAsync(
        string operationId, PromptAnswer answer, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationOutcome<T>?> GetOperationOutcomeAsync<T>(
        string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OverviewSnapshot> GetOverviewAsync(
        OverviewQuery? query = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<GameCard> GetGameAsync(string gameId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<DoctorReport> GetDoctorReportAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<GameTarget>> QueryTargetsAsync(
        TargetsQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<GameTarget> GetTargetAsync(
        string gameId, string targetId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanTargetSwitchAsync(
        string gameId, string targetId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<GameTarget>> SelectTargetAsync(
        TargetSelectCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<GameTarget>> CreateTargetAsync(
        GameTargetCreateCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<GameTarget>> DeleteTargetAsync(
        GameTargetDeleteCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<GameTargetCheckpoint>> QueryCheckpointsAsync(
        CheckpointQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<GameTargetCheckpoint>> CreateCheckpointAsync(
        CheckpointCreateCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<GameTargetCheckpointRestore>> RestoreCheckpointAsync(
        CheckpointRestoreCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<LaunchPlanView> PreviewLaunchAsync(
        LaunchCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<LaunchOutcome>> LaunchAsync(
        LaunchCommand command, ConsentGrant consent, string? idempotencyKey = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<ContentProfile>> QueryContentProfilesAsync(
        ContentProfilesQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentProfile> GetContentProfileAsync(
        string gameId, string instanceId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<ContentPackage>> SearchContentAsync(
        ContentSearchQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentPlanView> PlanContentAsync(
        ContentPlanCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentApplyOutcome>> ApplyContentAsync(
        ContentApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentProfile> SetContentEnabledAsync(
        ContentToggleCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentProfile> ReorderContentAsync(
        ContentOrderCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentProfile> SortContentAsync(
        ContentSortCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentDeploymentState> GetDeploymentStateAsync(
        DeploymentQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentDeploymentPlanView> PlanDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentDeploymentResult>> ApplyDeploymentAsync(
        DeploymentApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<LauncherContentDeploymentVerification> VerifyDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentDeploymentIngestResult>> IngestDeploymentAsync(
        DeploymentIngestCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanDeploymentPurgeAsync(
        DeploymentPurgePlanQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentDeploymentResult>> PurgeDeploymentAsync(
        DeploymentPurgeCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<ContentPackGeneration>> QueryPackGenerationsAsync(
        PackQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentPackCheck> CheckPackAsync(
        PackCheckQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanPackApplyAsync(
        PackApplyPlanQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentPackResult>> ApplyPackAsync(
        PackApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentPackResult>> PinPackAsync(
        PackPinCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanPackRollbackAsync(
        PackRollbackPlanQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentPackResult>> RollbackPackAsync(
        PackRollbackCommand command, string? idempotencyKey = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<ContentUpdateStatus>> QueryContentUpdatesAsync(
        ContentUpdatesQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanContentUpdateCheckAsync(
        ContentUpdateCheckQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentUpdateCheckOutcome>> CheckContentUpdateAsync(
        ContentUpdateCheckCommand command, string? idempotencyKey = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<ContentUpdatePolicy> SetContentUpdatePolicyAsync(
        ContentUpdatePolicyCommand command, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<EffectPlanView> PlanContentUpdateAsync(
        ContentUpdatePlanQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<ContentUpdateResult>> ApplyContentUpdateAsync(
        ContentUpdateApplyCommand command, string? idempotencyKey = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<AccountsState> QueryAccountsAsync(
        AccountsQuery? query = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Page<AccountBinding>> QueryAccountBindingsAsync(
        string? consumerId = null, PageRequest? page = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<AccountBinding> SetAccountBindingAsync(
        string consumerId, string accountId, ConsentGrant consent, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<AccountLoginOutcome>> StartLoginAsync(
        AccountLoginCommand command, ConsentGrant consent, string? idempotencyKey = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<AccountRefreshOutcome>> RefreshAccountAsync(
        string accountId, ConsentGrant consent, string? idempotencyKey = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<OperationHandle<AccountRemoveOutcome>> RemoveAccountAsync(
        string accountId, ConsentGrant consent, string? idempotencyKey = null,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<SettingsSnapshot> GetSettingsAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<SettingView> GetSettingAsync(string key, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<SettingView> SetSettingAsync(
        string key, string value, ConsentGrant consent, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<LocalIdentity?> GetLocalIdentityAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<LocalIdentity> RenameLocalIdentityAsync(
        string displayName, ConsentGrant consent, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<InstanceDiagnosticsReport> QueryInstanceDiagnosticsAsync(
        InstanceDiagnosticsQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<InstanceDiagnosticsReport?> GetLastInstanceDiagnosticsAsync(
        string gameId, string instanceId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<InstanceLogTail> ReadInstanceLogAsync(
        InstanceLogQuery query, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public IAsyncEnumerable<StateEvent> WatchStateAsync(
        StateCursor cursor, StateQuery? filter = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    private static async IAsyncEnumerable<OperationEvent> EmptyEvents(
        [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }
}

internal static class DaemonTestData
{
    internal static DaemonStatusSnapshot Snapshot(
        string? daemonVersion = null,
        int? wireVersion = null,
        int? apiMajor = null,
        int? apiMinor = null,
        string? moduleContractVersion = null,
        int activeOperations = 0,
        bool draining = false) =>
        new(
            daemonVersion ?? LauncherIdentity.Version(),
            wireVersion ?? DaemonWire.WireVersion,
            apiMajor ?? ApplicationApiVersion.Major,
            apiMinor ?? ApplicationApiVersion.Minor,
            "epoch-1",
            Environment.ProcessId,
            moduleContractVersion ?? ModuleContract.Version.ToString(),
            "gen-1",
            "digest-1",
            "permissive",
            1,
            DateTimeOffset.UtcNow.AddMinutes(-1),
            activeOperations,
            1,
            0,
            draining,
            DaemonCapabilities.Operations
                | DaemonCapabilities.OperationWatch
                | DaemonCapabilities.DaemonControl
                | DaemonCapabilities.Drain
                | DaemonCapabilities.Reload,
            DaemonLimits.MaxFrameBytes,
            DaemonLimits.MaxEventHistory,
            DaemonLimits.MaxRetainedOperations,
            DaemonLimits.MaxConcurrentCallsPerConnection,
            DaemonLimits.MaxStreamsPerConnection);

    internal static DaemonClientStatus RunningStatus(
        int? pid = 4242,
        bool pidAlive = true,
        DaemonStatusSnapshot? snapshot = null,
        string endpoint = "/tmp/rook-test/daemon.sock") =>
        new(true, pid, pidAlive, endpoint, snapshot ?? Snapshot());

    internal static OperationSummary Summary(
        string operationId = "op-1",
        string title = "Install pack",
        OperationStatus status = OperationStatus.Running,
        double fraction = 0.5,
        string? stage = "Downloading",
        DateTimeOffset? startedAt = null,
        DateTimeOffset? completedAt = null) =>
        new(
            operationId,
            title,
            "test.operation",
            status,
            fraction,
            stage,
            startedAt ?? new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero),
            completedAt,
            3);

    internal static IAsyncEnumerable<OperationEvent> Events(
        params OperationEvent[] events) => Stream(events, CancellationToken.None);

    internal static async IAsyncEnumerable<OperationEvent> Stream(
        IReadOnlyList<OperationEvent> events,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var evt in events)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return evt;
        }
    }
}
