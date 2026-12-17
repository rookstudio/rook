using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Product.Api;

namespace Re.Application.Operations;

/// <summary>One durable operation aggregate: its record plus its bounded event journal, written as
/// one component row so the terminal status, result payload and terminal event always commit
/// atomically. Cut 2 registers this component through a product plugin before the daemon opens
/// the component store.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record StoredOperationRecord
{
    public const string ComponentId = "re.application/operation";
    public const int SchemaVersion = 1;

    public OperationRecord Record { get; init; } = new();
    public IReadOnlyList<OperationEvent> Events { get; init; } = [];
}

/// <summary>The durable idempotency index binding a request key to one operation id. It is rebuilt
/// from operation rows if a crash lands between the operation write and the index write.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record StoredOperationIdempotency
{
    public const string ComponentId = "re.application/operation-idempotency";
    public const int SchemaVersion = 1;

    public string IdempotencyKey { get; init; } = string.Empty;
    public string OperationId { get; init; } = string.Empty;
}

/// <summary>The durable operation store over the existing version-checking component store seam.
/// No new database or service: each operation aggregate lives at
/// <c>re.application/operation</c> and the idempotency index at
/// <c>re.application/operation-idempotency</c>.</summary>
public sealed class StoreOperationStore : IOperationStore
{
    private readonly IStore _store;
    private readonly SemaphoreSlim _startGate = new(1, 1);

    /// <summary>Creates a store over the supplied component store.</summary>
    public StoreOperationStore(IStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>The component ids the composition must register with the product store.</summary>
    public static IReadOnlyList<string> ComponentIds { get; } =
    [
        StoredOperationRecord.ComponentId,
        StoredOperationIdempotency.ComponentId,
    ];

    private static EntityRef OperationRef(string operationId) =>
        new(StoredOperationRecord.ComponentId, operationId);

    private static EntityRef IdempotencyRef(string idempotencyKey)
    {
        var hash = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey)));
        return new EntityRef(StoredOperationIdempotency.ComponentId, hash);
    }

    /// <inheritdoc />
    public async Task<OperationRecord?> FindIdempotentAsync(
        string idempotencyKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ct.ThrowIfCancellationRequested();
        var reference = IdempotencyRef(idempotencyKey);
        var binding = await _store
            .GetAsync<StoredOperationIdempotency>(reference, ct)
            .ConfigureAwait(false);
        if (binding is not null)
        {
            if (string.Equals(binding.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
            {
                var operation = await _store
                    .GetAsync<StoredOperationRecord>(OperationRef(binding.OperationId), ct)
                    .ConfigureAwait(false);
                if (operation is not null
                    && string.Equals(
                        operation.Record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
                {
                    return operation.Record;
                }
            }
            // A binding whose target operation row is missing or mismatched is dangling and
            // must not permanently shadow a usable key.
            await _store.DeleteAsync<StoredOperationIdempotency>(reference, ct)
                .ConfigureAwait(false);
        }

        // Repair a missing/orphan index after a crash between the operation write and the
        // idempotency write (or after an earlier dangling binding was removed).
        StoredOperationRecord? match = null;
        await foreach (var (_, stored) in _store
            .QueryAsync<StoredOperationRecord>(ct)
            .ConfigureAwait(false))
        {
            if (!string.Equals(stored.Record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
                continue;
            if (match is null || CompareStart(stored.Record, match.Record) < 0)
                match = stored;
        }
        if (match is null)
            return null;
        await SaveIdempotencyAsync(idempotencyKey, match.Record.OperationId, ct)
            .ConfigureAwait(false);
        return match.Record;
    }

    /// <inheritdoc />
    public async Task SaveIdempotencyAsync(
        string idempotencyKey, string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        var reference = IdempotencyRef(idempotencyKey);
        var existing = await _store
            .GetAsync<StoredOperationIdempotency>(reference, ct)
            .ConfigureAwait(false);
        if (existing is not null
            && string.Equals(existing.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
        {
            if (string.Equals(existing.OperationId, operationId, StringComparison.Ordinal))
            {
                var boundOperation = await _store
                    .GetAsync<StoredOperationRecord>(OperationRef(operationId), ct)
                    .ConfigureAwait(false);
                if (boundOperation is not null
                    && string.Equals(
                        boundOperation.Record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
                {
                    return;
                }
            }
            else
            {
                var boundOperation = await _store
                    .GetAsync<StoredOperationRecord>(OperationRef(existing.OperationId), ct)
                    .ConfigureAwait(false);
                if (boundOperation is not null
                    && string.Equals(
                        boundOperation.Record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
                {
                    return; // First live binding wins; recovery never rebinds a live key.
                }
            }
        }
        var operation = await _store
            .GetAsync<StoredOperationRecord>(OperationRef(operationId), ct)
            .ConfigureAwait(false);
        if (operation is null)
        {
            throw new InvalidOperationException(
                $"Operation '{operationId}' does not exist; refusing to bind an idempotency key.");
        }
        if (!string.Equals(operation.Record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Operation '{operationId}' belongs to a different idempotency key.");
        }
        // Absent, mismatched or dangling existing rows are replaced atomically by this write.
        await _store.SetAsync(
            reference,
            new StoredOperationIdempotency
            {
                IdempotencyKey = idempotencyKey,
                OperationId = operationId,
            },
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task StartAsync(OperationRecord record, CancellationToken ct = default)
    {
        OperationStoreSupport.ValidateStart(record);
        ct.ThrowIfCancellationRequested();
        await _startGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StartCoreAsync(record, ct).ConfigureAwait(false);
        }
        finally
        {
            _startGate.Release();
        }
    }

    private async Task StartCoreAsync(OperationRecord record, CancellationToken ct)
    {
        var reference = OperationRef(record.OperationId);
        var existing = await _store.GetAsync<StoredOperationRecord>(reference, ct)
            .ConfigureAwait(false);
        if (existing is not null)
            throw new InvalidOperationException($"Operation '{record.OperationId}' already exists.");
        var bound = await FindIdempotentAsync(record.IdempotencyKey, ct).ConfigureAwait(false);
        if (bound is not null
            && !string.Equals(bound.OperationId, record.OperationId, StringComparison.Ordinal))
        {
            throw Conflict(record.IdempotencyKey, bound.OperationId);
        }
        await _store.SetAsync(
            reference,
            new StoredOperationRecord { Record = record, Events = [] },
            ct).ConfigureAwait(false);
        try
        {
            await SaveIdempotencyAsync(record.IdempotencyKey, record.OperationId, ct)
                .ConfigureAwait(false);
        }
        catch
        {
            // The start row must not survive without its idempotency binding (and a committed
            // binding must never point at a deleted row). Remove the binding first when it points
            // at this operation; if that fails, keep the pair intact and surface the failure.
            var binding = await TryGetBindingAsync(record.IdempotencyKey).ConfigureAwait(false);
            var removeOperation = true;
            if (binding is not null
                && string.Equals(binding.IdempotencyKey, record.IdempotencyKey, StringComparison.Ordinal)
                && string.Equals(binding.OperationId, record.OperationId, StringComparison.Ordinal))
            {
                try
                {
                    await _store.DeleteAsync<StoredOperationIdempotency>(
                        IdempotencyRef(record.IdempotencyKey), CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                    removeOperation = false;
                }
            }
            if (removeOperation)
            {
                await _store.DeleteAsync<StoredOperationRecord>(reference, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            throw;
        }

        var finalBinding = await TryGetBindingAsync(record.IdempotencyKey).ConfigureAwait(false);
        if (finalBinding is null
            || !string.Equals(finalBinding.IdempotencyKey, record.IdempotencyKey, StringComparison.Ordinal)
            || !string.Equals(finalBinding.OperationId, record.OperationId, StringComparison.Ordinal))
        {
            // Another writer won the key between our initial lookup and binding write. Remove our
            // now-unbound start row and report a typed conflict instead of running a duplicate.
            await _store.DeleteAsync<StoredOperationRecord>(reference, CancellationToken.None)
                .ConfigureAwait(false);
            throw Conflict(record.IdempotencyKey, finalBinding?.OperationId);
        }
    }

    private async Task<StoredOperationIdempotency?> TryGetBindingAsync(string idempotencyKey) =>
        await _store.GetAsync<StoredOperationIdempotency>(
                IdempotencyRef(idempotencyKey), CancellationToken.None)
            .ConfigureAwait(false);

    private static int CompareStart(OperationRecord left, OperationRecord right)
    {
        var time = left.StartedAt.CompareTo(right.StartedAt);
        return time != 0 ? time : StringComparer.Ordinal.Compare(left.OperationId, right.OperationId);
    }

    private static ApiException Conflict(string idempotencyKey, string? operationId) =>
        new(new ApiError(
            ApiErrorCodes.OperationIdConflict,
            "The idempotency key is already bound to another operation.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["idempotencyKey"] = idempotencyKey,
                ["operationId"] = operationId ?? string.Empty,
            }));

    /// <inheritdoc />
    public async Task UpdateAsync(OperationRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ct.ThrowIfCancellationRequested();
        var aggregate = await RequireAsync(record.OperationId, ct).ConfigureAwait(false);
        if (aggregate.Record.IsTerminal)
            throw new InvalidOperationException("A terminal operation record is immutable.");
        if (record.IsTerminal)
            throw new InvalidOperationException("Use CompleteAsync for a terminal record.");
        await _store.SetAsync(
            OperationRef(record.OperationId),
            aggregate with { Record = record },
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task AppendEventAsync(
        OperationRecord record,
        OperationEvent evt,
        int historyLimit,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        ct.ThrowIfCancellationRequested();
        var aggregate = await RequireAsync(record.OperationId, ct).ConfigureAwait(false);
        OperationStoreSupport.ValidateEvent(record, evt, aggregate.Record);
        var events = OperationEventRetention.Trim(
            aggregate.Events.Append(evt).ToArray(), historyLimit);
        await _store.SetAsync(
            OperationRef(record.OperationId),
            new StoredOperationRecord { Record = record, Events = events },
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task CompleteAsync(
        OperationRecord record,
        IReadOnlyList<OperationEvent> history,
        OperationFinishedEvent terminal,
        int historyLimit,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        ct.ThrowIfCancellationRequested();
        var aggregate = await RequireAsync(record.OperationId, ct).ConfigureAwait(false);
        OperationStoreSupport.ValidateComplete(record, history, terminal, aggregate.Record);
        var retained = OperationEventRetention.Trim(history, historyLimit);
        if (retained.Count == 0
            || retained[^1] is not OperationFinishedEvent kept
            || kept.Sequence != terminal.Sequence)
        {
            throw new InvalidOperationException(
                "The retained terminal history must end with the terminal event.");
        }
        // One aggregate write commits status, diagnostics, result payload and terminal event.
        await _store.SetAsync(
            OperationRef(record.OperationId),
            new StoredOperationRecord { Record = record, Events = retained },
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OperationRecord>> LoadInflightAsync(
        CancellationToken ct = default)
    {
        var records = await QueryAsync(new OperationsQuery(IncludeFinished: false), ct)
            .ConfigureAwait(false);
        return records
            .OrderBy(record => record.StartedAt)
            .ThenBy(record => record.OperationId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<OperationRecord?> LoadAsync(
        string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        var aggregate = await _store
            .GetAsync<StoredOperationRecord>(OperationRef(operationId), ct)
            .ConfigureAwait(false);
        return aggregate?.Record;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OperationRecord>> QueryAsync(
        OperationsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        var records = new List<OperationRecord>();
        await foreach (var (_, stored) in _store
            .QueryAsync<StoredOperationRecord>(ct)
            .ConfigureAwait(false))
        {
            records.Add(stored.Record);
        }
        return OperationStoreSupport.FilterAndSort(records, query);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OperationEvent>> LoadEventsAsync(
        string operationId, long afterSequence, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        var aggregate = await _store
            .GetAsync<StoredOperationRecord>(OperationRef(operationId), ct)
            .ConfigureAwait(false);
        return aggregate is null
            ? []
            : aggregate.Events.Where(item => item.Sequence > afterSequence).ToArray();
    }

    /// <inheritdoc />
    public async Task<int> PruneAsync(
        int maxRetainedOperations,
        int maxEventsPerOperation,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetainedOperations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEventsPerOperation, 1);
        ct.ThrowIfCancellationRequested();
        await _startGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await PruneCoreAsync(maxRetainedOperations, maxEventsPerOperation, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _startGate.Release();
        }
    }

    private async Task<int> PruneCoreAsync(
        int maxRetainedOperations,
        int maxEventsPerOperation,
        CancellationToken ct)
    {
        var rows = new List<(EntityRef Entity, StoredOperationRecord Value)>();
        await foreach (var row in _store.QueryAsync<StoredOperationRecord>(ct).ConfigureAwait(false))
            rows.Add(row);

        var finished = rows
            .Select(row => row.Value.Record)
            .Where(record => record.IsTerminal)
            .ToArray();
        var evicted = OperationStoreSupport.EvictionOrder(finished)
            .Take(Math.Max(0, finished.Length - maxRetainedOperations))
            .ToArray();
        foreach (var record in evicted)
        {
            var idempotencyRef = IdempotencyRef(record.IdempotencyKey);
            var binding = await _store
                .GetAsync<StoredOperationIdempotency>(idempotencyRef, ct)
                .ConfigureAwait(false);
            if (binding is not null
                && string.Equals(binding.OperationId, record.OperationId, StringComparison.Ordinal))
            {
                await _store.DeleteAsync<StoredOperationIdempotency>(idempotencyRef, ct)
                    .ConfigureAwait(false);
            }
            await _store.DeleteAsync<StoredOperationRecord>(
                OperationRef(record.OperationId), ct).ConfigureAwait(false);
        }

        var evictedIds = evicted
            .Select(record => record.OperationId)
            .ToHashSet(StringComparer.Ordinal);
        var remainingById = new Dictionary<string, OperationRecord>(StringComparer.Ordinal);
        foreach (var (_, stored) in rows)
        {
            if (!evictedIds.Contains(stored.Record.OperationId))
                remainingById[stored.Record.OperationId] = stored.Record;
            var trimmed = OperationEventRetention.Trim(stored.Events, maxEventsPerOperation);
            if (evictedIds.Contains(stored.Record.OperationId)
                || trimmed.Count == stored.Events.Count)
            {
                continue;
            }
            await _store.SetAsync(
                OperationRef(stored.Record.OperationId),
                stored with { Events = trimmed },
                ct).ConfigureAwait(false);
        }

        var remainingByKey = new Dictionary<string, OperationRecord>(StringComparer.Ordinal);
        foreach (var record in remainingById.Values)
        {
            if (string.IsNullOrWhiteSpace(record.IdempotencyKey))
                continue;
            if (!remainingByKey.TryGetValue(record.IdempotencyKey, out var current)
                || CompareStart(record, current) < 0)
            {
                remainingByKey[record.IdempotencyKey] = record;
            }
        }
        var bindings = new List<(EntityRef Entity, StoredOperationIdempotency Value)>();
        await foreach (var row in _store
            .QueryAsync<StoredOperationIdempotency>(ct)
            .ConfigureAwait(false))
        {
            bindings.Add(row);
        }
        foreach (var (entity, binding) in bindings)
        {
            if (!string.IsNullOrWhiteSpace(binding.IdempotencyKey)
                && remainingById.TryGetValue(binding.OperationId, out var bound)
                && string.Equals(
                    bound.IdempotencyKey, binding.IdempotencyKey, StringComparison.Ordinal))
            {
                continue;
            }
            var canonical = string.IsNullOrWhiteSpace(binding.IdempotencyKey)
                ? entity
                : IdempotencyRef(binding.IdempotencyKey);
            if (!string.IsNullOrWhiteSpace(binding.IdempotencyKey)
                && remainingByKey.TryGetValue(binding.IdempotencyKey, out var replacement))
            {
                if (entity != canonical)
                {
                    await _store.DeleteAsync<StoredOperationIdempotency>(entity, ct)
                        .ConfigureAwait(false);
                }
                await _store.SetAsync(
                    canonical,
                    new StoredOperationIdempotency
                    {
                        IdempotencyKey = binding.IdempotencyKey,
                        OperationId = replacement.OperationId,
                    },
                    ct).ConfigureAwait(false);
                continue;
            }
            await _store.DeleteAsync<StoredOperationIdempotency>(entity, ct)
                .ConfigureAwait(false);
            if (entity != canonical)
            {
                await _store.DeleteAsync<StoredOperationIdempotency>(canonical, ct)
                    .ConfigureAwait(false);
            }
        }
        return evicted.Length;
    }

    private async Task<StoredOperationRecord> RequireAsync(
        string operationId, CancellationToken ct)
    {
        var aggregate = await _store
            .GetAsync<StoredOperationRecord>(OperationRef(operationId), ct)
            .ConfigureAwait(false);
        return aggregate ?? throw new InvalidOperationException(
            $"Operation '{operationId}' is not present in the store.");
    }
}
