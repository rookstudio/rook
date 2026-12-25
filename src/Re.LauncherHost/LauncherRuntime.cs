using System.Globalization;
using Microsoft.Data.Sqlite;
using Re.Application;
using Re.Application.Api;
using Re.Application.Operations;
using Re.Host;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.LauncherHost;

/// <summary>Process-scoped launcher runtime for the W2 application surface: one durable operation
/// store over the shared component store, one <see cref="ApplicationCore"/> (one state hub, one
/// coordinator ledger, one effect planner lock) and the generation manager that swaps
/// generation-scoped module sets/APIs under leases. Created once per daemon process; the CLI
/// one-shot keeps its own ephemeral store path.</summary>
internal sealed class LauncherRuntime : IAsyncDisposable
{
    /// <summary>Operation event history retained per operation (aligned with the typed daemon
    /// protocol limit).</summary>
    internal const int DefaultEventHistoryLimit = 512;

    /// <summary>Terminal operations retained in the coordinator ledger (aligned with the typed
    /// daemon protocol limit).</summary>
    internal const int DefaultRetainedOperationLimit = 256;

    private readonly StoreOperationStore _operationStore;
    private readonly Func<ModuleTrustPolicy, IGuestGrantConsent?, CancellationToken, Task<PendingGeneration>> _prepare;
    private readonly Func<long> _externalStateRevision;
    private int _historyLimit = DefaultEventHistoryLimit;
    private int _retention = DefaultRetainedOperationLimit;
    private int _disposed;

    private LauncherRuntime(
        HostRuntime runtime,
        StoreOperationStore operationStore,
        TimeProvider time,
        Func<long> externalStateRevision,
        Func<LauncherRuntime, ModuleTrustPolicy, CancellationToken, Task<PendingGeneration>>? loader)
    {
        Runtime = runtime;
        _operationStore = operationStore;
        Time = time;
        _externalStateRevision = externalStateRevision;
        DaemonEpoch = Guid.NewGuid().ToString("n");
        _prepare = loader is null
            ? (trust, consent, ct) => LauncherGenerationFactory.PrepareAsync(Runtime, trust, Time, null, ct, consent)
            : (trust, _, ct) => loader(this, trust, ct);
    }

    internal HostRuntime Runtime { get; }
    internal PluginHost Host => Runtime.Host;
    internal StoreOperationStore OperationStore => _operationStore;
    internal TimeProvider Time { get; }
    internal ApplicationCore Core { get; private set; } = null!;
    internal GenerationManager Generations { get; private set; } = null!;
    internal string DaemonEpoch { get; }
    internal Func<long> ExternalStateRevision => _externalStateRevision;
    internal TimeSpan ExternalStatePollInterval => TimeSpan.FromMilliseconds(500);
    internal IReadOnlyList<ApiDiagnostic> RecoveryDiagnostics { get; private set; } = [];
    internal ModuleTrustPolicy CurrentTrust { get; private set; } = ModuleTrustPolicy.Permissive;

    internal void ReportExternalStateProbeError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Console.Error.WriteLine(
            "daemon: external state revision probe failed: "
            + ApiRedaction.RedactText(exception.Message));
    }

    internal static Task<LauncherRuntime> CreateAsync(
        HostRuntime runtime,
        CancellationToken ct = default) =>
        CreateAsync(
            runtime,
            externalRevision: null,
            time: null,
            generationLoader: null,
            historyLimit: DefaultEventHistoryLimit,
            retention: DefaultRetainedOperationLimit,
            ct);

    internal static Task<LauncherRuntime> CreateAsync(
        HostRuntime runtime,
        Func<long>? externalRevision,
        TimeProvider? time,
        Func<LauncherRuntime, ModuleTrustPolicy, CancellationToken, Task<PendingGeneration>>? generationLoader,
        CancellationToken ct = default) =>
        CreateAsync(
            runtime,
            externalRevision,
            time,
            generationLoader,
            DefaultEventHistoryLimit,
            DefaultRetainedOperationLimit,
            ct);

    internal static async Task<LauncherRuntime> CreateAsync(
        HostRuntime runtime,
        Func<long>? externalRevision,
        TimeProvider? time,
        Func<LauncherRuntime, ModuleTrustPolicy, CancellationToken, Task<PendingGeneration>>? generationLoader,
        int historyLimit,
        int retention,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(retention, 1);
        await runtime.EnsureDaemonHostAsync(ct).ConfigureAwait(false);
        var operationStore = new StoreOperationStore(runtime.Host.Store);
        var effectiveTime = time ?? TimeProvider.System;
        var revision = externalRevision ?? new SqliteStoreRevisionProbe(runtime.Paths.Store).Read;
        var launcher = new LauncherRuntime(
            runtime, operationStore, effectiveTime, revision, generationLoader)
        {
            _historyLimit = historyLimit,
            _retention = retention,
        };
        await launcher.InitializeAsync(ct).ConfigureAwait(false);
        return launcher;
    }

    private async Task InitializeAsync(CancellationToken ct)
    {
        var initialTrust = Runtime.ModuleTrust;
        var manager = new GenerationManager(this, _prepare, initialTrust);
        Generations = manager;
        PendingGeneration? pending = null;
        try
        {
            // Kernel/module recovery and durable operation recovery run once before the initial
            // generation loads. The daemon holds its startup lease around this call, so a losing
            // second daemon process never consumes another process's in-flight rows or prepared
            // module journal.
            var recoveryDiagnostics = await RunStartupRecoveryAsync(ct).ConfigureAwait(false);
            RecoveryDiagnostics = recoveryDiagnostics;

            // The core's state hub is built with a provisional identity because durable operation
            // recovery must happen before the generation is prepared. Generation initialization
            // installs the prepared catalog identity before any snapshot or watcher is served.
            var bootstrap = new ApplicationApiDependencies
            {
                Games = new GameStatusRegistry(),
                CatalogGeneration = "bootstrap",
                CatalogDigest = "bootstrap",
                TrustMode = initialTrust.Mode == ModuleTrustMode.Pinned ? "pinned" : "permissive",
                ModuleContractVersion = ModuleContract.Version.ToString(CultureInfo.InvariantCulture),
                Time = Time,
                ExternalStateRevision = _externalStateRevision,
                ExternalStatePollInterval = ExternalStatePollInterval,
                ExternalStateProbeError = ReportExternalStateProbeError,
            };
            Core = ApplicationCore.Create(
                bootstrap,
                _operationStore,
                DaemonEpoch,
                historyLimit: _historyLimit,
                retention: _retention);
            manager.AttachCore(Core);
            await Core.Operations.RecoverAsync(ct, recoveryDiagnostics).ConfigureAwait(false);

            pending = await _prepare(initialTrust, null, ct).ConfigureAwait(false);
            await manager.InitializeAsync(pending, ct).ConfigureAwait(false);
            pending = null;
            CurrentTrust = manager.CurrentTrust;
        }
        finally
        {
            if (pending is not null)
                await pending.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<ApiDiagnostic>> RunStartupRecoveryAsync(CancellationToken ct)
    {
        var diagnostics = new List<ApiDiagnostic>(2);
        var moduleRecovery = Runtime.RecoverModuleDelivery();
        if (moduleRecovery.Error is not null)
            throw new ModuleRecoveryFailedException(moduleRecovery.Error);
        diagnostics.Add(new ApiDiagnostic(
            "recovery.module",
            ApiSeverity.Info,
            "Module delivery recovery completed under the daemon startup lease.",
            Details: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["status"] = "clean",
            }));

        await using var session = new KernelSession(Runtime.Workspace, []);
        var report = await session.RecoverAsync(ct).ConfigureAwait(false);
        var steps = report.Steps.Count.ToString(CultureInfo.InvariantCulture);
        var quarantined = report.Quarantined.Count.ToString(CultureInfo.InvariantCulture);
        var summary = report.Steps.Count == 0
            ? "Kernel recovery found no interrupted effects."
            : $"Kernel recovery reconciled {steps} interrupted step(s); {quarantined} quarantined.";
        diagnostics.Add(new ApiDiagnostic(
            "recovery.kernel",
            report.Quarantined.Count > 0 ? ApiSeverity.Warning : ApiSeverity.Info,
            summary,
            Details: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["steps"] = steps,
                ["quarantined"] = quarantined,
                ["retryable"] = report.Retryable.Count.ToString(CultureInfo.InvariantCulture),
            }));
        Console.Error.WriteLine($"daemon: {summary}");
        return diagnostics;
    }

    internal void UpdateCurrentTrust(ModuleTrustPolicy trust) => CurrentTrust = trust;

    internal void StartScheduling(CancellationToken ct) => Generations.StartScheduling(ct);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        if (Generations is not null)
            await Generations.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Startup module-delivery recovery refused cleanly; the composition reports it and exits
/// instead of serving modules from a half-swapped tree.</summary>
internal sealed class ModuleRecoveryFailedException(string message) : Exception(message);

/// <summary>Reads a bounded durable mutation revision from the shared SQLite product store.
/// It hashes the component count and sum of per-row revisions excluding operation/ledger rows,
/// the host-internal scheduled-window dedup record and heartbeat-only observation timestamps
/// on the Discord presence state and active play session rows; inserts, meaningful updates,
/// deletes and external CLI/module writers all change the value. The probe never writes; an
/// absent store reads as revision zero, while SQLite/IO failures surface to the caller so the
/// state hub emits a fail-closed external-write resync and reports the error.</summary>
internal sealed class SqliteStoreRevisionProbe
{
    private const string PlaySessionKind = "play.session";
    private const string DiscordStateKind = "discord.state";
    private readonly string _path;
    private sealed record Observations(long Count, long Revisions, ulong Content);
    private volatile Observations? _observations;

    internal SqliteStoreRevisionProbe(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    internal long Read()
    {
        if (!File.Exists(_path))
            return 0;
        // Any SQLite/IO/authorization failure propagates instead of returning a plausible zero:
        // the state hub turns it into one reported, fail-closed state.external-write resync.
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var snapshot = connection.BeginTransaction(deferred: true);
        long count;
        long sum;
        long observationCount;
        long observationSum;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = snapshot;
            command.CommandText =
                $"""
                SELECT COUNT(*), COALESCE(SUM(revision), 0),
                       COUNT(*) FILTER (WHERE kind IN ('{PlaySessionKind}', '{DiscordStateKind}')),
                       COALESCE(SUM(revision) FILTER (WHERE kind IN ('{PlaySessionKind}', '{DiscordStateKind}')), 0)
                FROM components
                WHERE kind NOT IN (
                    're.application/operation',
                    're.application/operation-idempotency',
                    're.launcher/scheduled-operation-dedup')
                """;
            using var reader = command.ExecuteReader();
            if (!reader.Read())
                return 0;
            count = reader.GetInt64(0);
            sum = reader.GetInt64(1);
            observationCount = reader.GetInt64(2);
            observationSum = reader.GetInt64(3);
        }

        var hash = Fnv1a(Fnv1a(14695981039346656037UL, count), sum - observationSum);
        if (observationCount == 0)
        {
            _observations = null;
            return unchecked((long)hash);
        }
        // Do not parse the entire play history on every poll. Both queries read one snapshot.
        var observations = _observations;
        if (observations is null || observations.Count != observationCount || observations.Revisions != observationSum)
            _observations = observations = new(observationCount, observationSum, ReadObservations(connection, snapshot));
        return unchecked((long)Fnv1a(hash, (long)observations.Content));
    }

    private static ulong ReadObservations(SqliteConnection connection, SqliteTransaction snapshot)
    {
        var hash = 14695981039346656037UL;
        // Presence and play-time heartbeats rewrite their observation timestamp every 15-30s.
        // Those rows still participate through their normalized content, so a real state change
        // (connectivity, activity, session state) invalidates cursors while a timestamp-only
        // heartbeat does not force a global resync.
        using (var command = connection.CreateCommand())
        {
            command.Transaction = snapshot;
            command.CommandText =
                $"""
                SELECT kind, id, type,
                    CASE kind
                        WHEN '{PlaySessionKind}' THEN json_remove(json, '$.Data.LastHeartbeatAt')
                        WHEN '{DiscordStateKind}' THEN json_remove(json, '$.Data.UpdatedAt')
                        ELSE json
                    END
                FROM components
                WHERE kind IN ('{PlaySessionKind}', '{DiscordStateKind}')
                ORDER BY kind, id, type
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                hash = Fnv1a(hash, reader.GetString(0));
                hash = Fnv1a(hash, reader.GetString(1));
                hash = Fnv1a(hash, reader.GetString(2));
                hash = Fnv1a(hash, reader.GetString(3));
            }
        }
        return hash;
    }

    private static ulong Fnv1a(ulong hash, long value)
    {
        for (int i = 0; i < sizeof(long); i++)
        {
            hash ^= unchecked((byte)value);
            value >>= 8;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private static ulong Fnv1a(ulong hash, string value)
    {
        foreach (var item in value)
        {
            hash ^= item;
            hash *= 1099511628211UL;
        }
        return hash;
    }
}
