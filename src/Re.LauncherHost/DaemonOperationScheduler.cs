using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Application;
using Re.Application.Api;
using Re.Application.ContentUpdates;
using Re.Modules;
using Re.Product;
using Re.Product.Api;

namespace Re.LauncherHost;

/// <summary>Daemon scheduled-update host. Each due game becomes one foreground operation in the
/// process-scoped coordinator ledger (kind <c>scheduled.content-update</c>) with an idempotency
/// key derived from the game, durable policy revision and due window, so a retry or restart in
/// the same window never duplicates the operation. It never calls the raw workflow outside the
/// ledger and stops before its generation is released.</summary>
internal sealed class DaemonOperationScheduler
{
    internal const string OperationKind = "scheduled.content-update";
    internal static readonly TimeSpan DefaultInitialDelay = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan DefaultPollInterval = TimeSpan.FromHours(6);
    internal static readonly TimeSpan DefaultOfficialAddonRefreshInterval = TimeSpan.FromHours(6);

    private readonly HostGeneration _generation;
    private readonly ApplicationCore _core;
    private readonly TimeProvider _time;
    private readonly Func<(TimeSpan InitialDelay, TimeSpan PollInterval)> _timing;
    private readonly Func<TimeSpan?> _officialAddonRefreshInterval;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _scheduleGate = new(1, 1);
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private Task? _stopTask;
    private int _started;

    internal DaemonOperationScheduler(HostGeneration generation, ApplicationCore core)
        : this(
            generation,
            core,
            TimeProvider.System,
            static () => (DefaultInitialDelay, DefaultPollInterval))
    {
    }

    internal DaemonOperationScheduler(
        HostGeneration generation,
        ApplicationCore core,
        TimeProvider time)
        : this(
            generation,
            core,
            time,
            static () => (DefaultInitialDelay, DefaultPollInterval))
    {
    }

    internal DaemonOperationScheduler(
        HostGeneration generation,
        ApplicationCore core,
        TimeProvider time,
        Func<(TimeSpan InitialDelay, TimeSpan PollInterval)> timing)
        : this(
            generation,
            core,
            time,
            timing,
            static () => DefaultOfficialAddonRefreshInterval)
    {
    }

    internal DaemonOperationScheduler(
        HostGeneration generation,
        ApplicationCore core,
        TimeProvider time,
        Func<(TimeSpan InitialDelay, TimeSpan PollInterval)> timing,
        TimeSpan? officialAddonRefreshInterval)
        : this(
            generation,
            core,
            time,
            timing,
            () => officialAddonRefreshInterval)
    {
    }

    internal DaemonOperationScheduler(
        HostGeneration generation,
        ApplicationCore core,
        TimeProvider time,
        Func<(TimeSpan InitialDelay, TimeSpan PollInterval)> timing,
        Func<TimeSpan?> officialAddonRefreshInterval)
    {
        _generation = generation ?? throw new ArgumentNullException(nameof(generation));
        _core = core ?? throw new ArgumentNullException(nameof(core));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _timing = timing ?? throw new ArgumentNullException(nameof(timing));
        _officialAddonRefreshInterval = officialAddonRefreshInterval
            ?? throw new ArgumentNullException(nameof(officialAddonRefreshInterval));
    }

    internal void Start(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;
        lock (_gate)
        {
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _loop = LoopAsync(_cts.Token);
        }
    }

    internal Task StopAsync()
    {
        lock (_gate)
        {
            if (_stopTask is not null)
                return _stopTask;
            _stopTask = StopCoreAsync();
            return _stopTask;
        }
    }

    private async Task StopCoreAsync()
    {
        Task? loop;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _cts;
            loop = _loop;
            _cts = null;
            _loop = null;
        }
        cts?.Cancel();
        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        cts?.Dispose();
    }

    private (TimeSpan InitialDelay, TimeSpan PollInterval) Timing()
    {
        var timing = _timing();
        var initial = timing.InitialDelay < TimeSpan.Zero ? TimeSpan.Zero : timing.InitialDelay;
        var poll = timing.PollInterval <= TimeSpan.Zero
            ? TimeSpan.FromMilliseconds(1)
            : timing.PollInterval;
        return (initial, poll);
    }

    private TimeSpan? RefreshInterval()
    {
        var interval = _officialAddonRefreshInterval();
        return interval is { } value && value > TimeSpan.Zero ? value : null;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var content = ContentLoopAsync(ct);
        var refresh = OfficialAddonRefreshLoopAsync(ct);
        try
        {
            await Task.WhenAll(content, refresh).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task ContentLoopAsync(CancellationToken ct)
    {
        try
        {
            var timing = Timing();
            await Task.Delay(timing.InitialDelay, _time, ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await RunDueOnceAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    Console.Error.WriteLine($"daemon: scheduled update: {exception.Message}");
                }
                await Task.Delay(Timing().PollInterval, _time, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task OfficialAddonRefreshLoopAsync(CancellationToken ct)
    {
        try
        {
            var interval = RefreshInterval();
            if (interval is not { } configured || FindOfficialAddonRefresh() is null)
                return;
            var initialDelay = Timing().InitialDelay;
            await Task.Delay(
                initialDelay > configured ? initialDelay : configured,
                _time,
                ct).ConfigureAwait(false);
            while (!ct.IsCancellationRequested)
            {
                await RefreshOfficialAddonsOnceAsync(ct).ConfigureAwait(false);
                interval = RefreshInterval();
                if (interval is not { } next)
                    return;
                await Task.Delay(next, _time, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogOfficialAddonRefreshFailure(exception.Message);
        }
    }

    private IOfficialAddonRefresh? FindOfficialAddonRefresh()
    {
        if (_generation.IsRetired)
            return null;
        try
        {
            return _generation.Services.Find<IOfficialAddonRefresh>();
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Runs one official add-on inventory refresh pass. The pass never reads the
    /// generation's startup authority or cached inventory: a missing or expired cache is exactly
    /// the state a refresh must recover from, and the callable service owns signature, host,
    /// freshness and watermark verification before promoting the cache. It skips cleanly when the
    /// composition provides no service. Non-cancellation failures are logged and never abort the
    /// surrounding scheduler; cancellation of <paramref name="ct"/> propagates.</summary>
    internal async Task<bool> RefreshOfficialAddonsOnceAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var refresh = FindOfficialAddonRefresh();
        if (refresh is null)
            return false;
        try
        {
            var result = await refresh.RefreshAsync(ct).ConfigureAwait(false);
            if (!result.Success)
            {
                LogOfficialAddonRefreshFailure(
                    string.IsNullOrWhiteSpace(result.Error)
                        ? "refresh failed without an error detail."
                        : result.Error);
            }
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogOfficialAddonRefreshFailure(exception.Message);
            return true;
        }
    }

    private static void LogOfficialAddonRefreshFailure(string message) =>
        Console.Error.WriteLine(
            $"daemon: official add-on refresh: {ApiRedaction.RedactText(message)}");

    /// <summary>Evaluates the current generation's durable update policies once and returns the
    /// number of new ledger operations started.</summary>
    internal Task<int> RunDueOnceAsync(CancellationToken ct = default) =>
        ScheduleDueAsync(_time.GetLocalNow(), ct);

    internal async Task<int> ScheduleDueAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await _scheduleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var updates = _generation.Services.Find<ContentUpdateWorkflow>();
            if (updates is null)
                return 0;
            // Placement gate before the workflow inspects any game contribution: an isolated or
            // unknown-ownership update provider must be refused rather than inspected in-process.
            await _generation.Dispatcher.AuthorizeContributionAsync(
                updates.GetType(), OperationKind, ct).ConfigureAwait(false);
            var games = _generation.Services.Find<IGameStatusRegistry>();
            if (games is not null)
            {
                foreach (var game in await games.ListAsync(ct).ConfigureAwait(false))
                {
                    if (game is IContentUpdate)
                    {
                        await _generation.Dispatcher.AuthorizeContributionAsync(
                            game.GetType(), OperationKind, ct).ConfigureAwait(false);
                    }
                }
            }
            var statuses = await updates.ListAsync(check: false, ct: ct).ConfigureAwait(false);
            var due = statuses
                .Where(row => row is not null
                    && row.Due
                    && row.Mode is ContentUpdateModes.Always or ContentUpdateModes.HighPriority)
                .OrderBy(row => row.GameId, StringComparer.Ordinal)
                .ToArray();
            if (due.Length == 0)
                return 0;

            var started = 0;
            foreach (var row in due)
            {
                ct.ThrowIfCancellationRequested();
                var policy = await updates.GetPolicyAsync(row.GameId, ct).ConfigureAwait(false);
                var policyRevision = PolicyRevision(policy);
                var window = DueWindow(policy, now);
                var idempotencyKey =
                    $"scheduled.content-update:{row.GameId}:{policyRevision}:{window}";
                if (await HasDurableDedupAsync(idempotencyKey, ct).ConfigureAwait(false))
                    continue;
                var operations = await _core.Operations.QueryOperationsAsync(
                    new OperationsQuery(GameId: row.GameId, IncludeFinished: true), ct)
                    .ConfigureAwait(false);
                var alreadyRecorded = operations.Items.FirstOrDefault(item =>
                    string.Equals(item.IdempotencyKey, idempotencyKey, StringComparison.Ordinal));
                if (alreadyRecorded is not null)
                {
                    await RecordDurableDedupAsync(
                        idempotencyKey,
                        row.GameId,
                        policyRevision,
                        window,
                        alreadyRecorded.OperationId,
                        ct).ConfigureAwait(false);
                    continue;
                }
                if (operations.Items.Any(item =>
                        string.Equals(item.Kind, OperationKind, StringComparison.Ordinal)
                        && item.Status is OperationStatus.Pending or OperationStatus.Running))
                {
                    continue;
                }

                var moduleId = await FindModuleIdAsync(row.GameId, ct).ConfigureAwait(false);
                // Route through the planned typed operation path (EffectPlanner plan/consent, policy
                // revision and due window in plan/operation metadata, placement-gated). The raw
                // ContentUpdateWorkflow.ApplyAsync entry point is never called outside the ledger.
                var handle = await _generation.StartScheduledContentUpdateAsync(
                    row.GameId,
                    row.InstanceId ?? null,
                    policy,
                    policyRevision,
                    window,
                    idempotencyKey,
                    moduleId,
                    ct).ConfigureAwait(false);
                await RecordDurableDedupAsync(
                    idempotencyKey,
                    row.GameId,
                    policyRevision,
                    window,
                    handle.OperationId,
                    ct).ConfigureAwait(false);
                if (!handle.AlreadyRunning)
                    started++;
            }
            return started;
        }
        finally
        {
            _scheduleGate.Release();
        }
    }

    private static EntityRef DedupRef(string key) =>
        new(
            ScheduledOperationDedupRecord.ComponentId,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))));

    private async Task<bool> HasDurableDedupAsync(string key, CancellationToken ct)
    {
        var store = _generation.Store;
        if (store is null)
            return false;
        var record = await store.GetAsync<ScheduledOperationDedupRecord>(
            DedupRef(key), ct).ConfigureAwait(false);
        return record is not null
            && string.Equals(record.Key, key, StringComparison.Ordinal);
    }

    private async Task RecordDurableDedupAsync(
        string key,
        string gameId,
        string policyRevision,
        string window,
        string operationId,
        CancellationToken ct)
    {
        var store = _generation.Store;
        if (store is null)
            return;
        await store.SetAsync(
            DedupRef(key),
            new ScheduledOperationDedupRecord
            {
                Key = key,
                GameId = gameId,
                PolicyRevision = policyRevision,
                DueWindow = window,
                OperationId = operationId,
                RecordedAt = _time.GetUtcNow(),
            },
            ct).ConfigureAwait(false);
    }

    private async Task<string?> FindModuleIdAsync(string gameId, CancellationToken ct)
    {
        var games = _generation.Services.Find<IGameStatusRegistry>();
        if (games is null)
            return null;
        var game = (await games.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(candidate => string.Equals(
                candidate.Id, gameId, StringComparison.Ordinal));
        if (game is null)
            return null;
        var ownership = _generation.Placement.ResolveOwner(game.GetType());
        return ownership.Kind switch
        {
            ModuleOwnershipKind.HostTrusted => null,
            ModuleOwnershipKind.Module => ownership.ModuleId,
            _ => throw new ApiException(new ApiError(
                ModuleOperationErrorCodes.OperationUnavailable,
                $"No admitted module owns scheduled game contribution '{game.GetType().FullName}'.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = game.GetType().FullName ?? game.GetType().Name,
                    ["operation"] = OperationKind,
                })),
        };
    }

    internal static string PolicyRevision(ContentUpdatePolicy policy)
    {
        var canonical = string.Join(
            '\n',
            policy.Mode ?? string.Empty,
            policy.WindowStart ?? string.Empty,
            policy.WindowEnd ?? string.Empty);
        return Hash("policy", canonical);
    }

    internal static string DueWindow(ContentUpdatePolicy policy, DateTimeOffset localNow)
    {
        var day = localNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        return policy.Mode == ContentUpdateModes.HighPriority
            ? $"high-priority:{day}"
            : $"{policy.Mode}:{day}:{policy.WindowStart ?? "00:00"}-{policy.WindowEnd ?? "24:00"}";
    }

    private static string Hash(params string[] parts)
    {
        var builder = new StringBuilder();
        foreach (var part in parts)
            builder.Append(part.Length.ToString(CultureInfo.InvariantCulture))
                .Append(':').Append(part).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }
}
