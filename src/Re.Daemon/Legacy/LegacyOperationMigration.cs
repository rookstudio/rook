using System.Globalization;
using Re.Abi;
using Re.Application;
using Re.Application.Api;
using Re.Application.Operations;
using Re.LauncherHost;
using Re.Product.Api;

namespace Re.Daemon.Legacy;

/// <summary>One-way startup migration of the pre-typed daemon rows under the startup lease.
/// Every interrupted legacy <c>re.daemon/operation</c> row becomes one sealed terminal typed
/// operation (<c>RecoveryRequired</c>) in the shared operation store with idempotency key
/// <c>"legacy:" + oldId</c> so a crash mid-migration retries idempotently; legacy
/// <c>re.daemon/command-history</c> rows are discarded without reconstruction. No argv command
/// session is ever revived and no process is spawned.</summary>
internal static class LegacyOperationMigration
{
    private const string LegacyOperationKindPrefix = "legacy.daemon.";

    internal static async Task RunAsync(IStore store, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var typedStore = new StoreOperationStore(store);
        var historyLimit = LauncherRuntime.DefaultEventHistoryLimit;
        var legacyRows = new List<(EntityRef Entity, DaemonOperationRecord Record)>();
        await foreach (var (entity, record) in store
            .QueryAsync<DaemonOperationRecord>(ct)
            .ConfigureAwait(false))
        {
            legacyRows.Add((entity, record));
        }
        foreach (var (entity, record) in legacyRows
                     .OrderBy(row => row.Record.StartedAt)
                     .ThenBy(row => row.Record.OperationId, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var legacyId = !string.IsNullOrWhiteSpace(record.OperationId)
                ? record.OperationId
                : entity.Id;
            var idempotencyKey = "legacy:" + legacyId;
            var existing = await typedStore.FindIdempotentAsync(idempotencyKey, ct)
                .ConfigureAwait(false);
            if (existing is null)
            {
                await MigrateAsync(typedStore, record, legacyId, idempotencyKey, historyLimit, ct)
                    .ConfigureAwait(false);
            }
            await store.DeleteAsync<DaemonOperationRecord>(entity, ct).ConfigureAwait(false);
        }

        var historyRows = new List<EntityRef>();
        await foreach (var (entity, _) in store
            .QueryAsync<DaemonCommandHistoryRecord>(ct)
            .ConfigureAwait(false))
        {
            historyRows.Add(entity);
        }
        foreach (var entity in historyRows)
        {
            ct.ThrowIfCancellationRequested();
            await store.DeleteAsync<DaemonCommandHistoryRecord>(entity, ct).ConfigureAwait(false);
        }
    }

    private static async Task MigrateAsync(
        StoreOperationStore typedStore,
        DaemonOperationRecord legacy,
        string legacyId,
        string idempotencyKey,
        int historyLimit,
        CancellationToken ct)
    {
        var now = TimeProvider.System.GetUtcNow();
        var startedAt = legacy.StartedAt == default ? now : legacy.StartedAt;
        var rawTitle = string.IsNullOrWhiteSpace(legacy.Title)
            ? "Legacy daemon operation"
            : ApiRedaction.RedactText(legacy.Title);
        if (string.IsNullOrWhiteSpace(rawTitle))
            rawTitle = "Legacy daemon operation";
        var title = rawTitle.Length <= 256 ? rawTitle : rawTitle[..256];
        var kind = LegacyOperationKindPrefix
            + (legacy.Kind == OperationKind.Command ? "command" : "kernel");
        var operationId = OperationIds.New();
        var contract = new OperationResultContract(string.Empty);
        var error = new ApiError(
            ApiErrorCodes.OperationInterrupted,
            "The legacy daemon operation was interrupted when the daemon stopped; it was sealed "
            + "for recovery without replay.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operationId"] = operationId,
                ["legacyOperationId"] = legacyId,
                ["legacyComponent"] = DaemonOperationRecord.ComponentId,
            });
        var diagnostic = new ApiDiagnostic(
            "recovery.legacy-import",
            ApiSeverity.Warning,
            "Migrated an interrupted legacy daemon row into the typed operation store as "
            + "RecoveryRequired without reconstructing its command session or replaying work.",
            Details: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["legacyOperationId"] = legacyId,
                ["legacyComponent"] = DaemonOperationRecord.ComponentId,
                ["operationId"] = operationId,
                ["legacyKind"] = legacy.Kind.ToString(),
            });
        IReadOnlyList<ApiDiagnostic> diagnostics = [diagnostic];
        var start = new OperationRecord
        {
            OperationId = operationId,
            IdempotencyKey = idempotencyKey,
            RequestFingerprint = "legacy:" + legacy.Kind.ToString() + ":" + legacyId,
            Kind = kind,
            Title = title,
            ResultContract = contract,
            Status = OperationStatus.Pending,
            StartedAt = startedAt,
            CatalogGeneration = "legacy",
            CatalogDigest = "legacy",
        };
        await typedStore.StartAsync(start, ct).ConfigureAwait(false);
        var completed = start with
        {
            Status = OperationStatus.RecoveryRequired,
            CompletedAt = now,
            LastSequence = 1,
            Error = error,
            Diagnostics = diagnostics,
            ResultPayload = null,
        };
        var terminal = new OperationFinishedEvent(
            operationId,
            1,
            now,
            OperationStatus.RecoveryRequired,
            error.Message,
            error,
            contract,
            diagnostics);
        IReadOnlyList<OperationEvent> history = [terminal];
        await typedStore.CompleteAsync(completed, history, terminal, historyLimit, ct)
            .ConfigureAwait(false);
    }
}
