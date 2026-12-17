using Re.Product.Api;

namespace Re.Application.Operations;

/// <summary>Process-scoped operation store for the in-process CLI one-shot runtime and tests. It
/// models the same atomic terminal commit and idempotency semantics as the durable store without
/// writing daemon ledger rows.</summary>
public sealed class InMemoryOperationStore : IOperationStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Aggregate> _operations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _idempotency = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<OperationRecord?> FindIdempotentAsync(
        string idempotencyKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_idempotency.TryGetValue(idempotencyKey, out var operationId)
                && _operations.TryGetValue(operationId, out var aggregate))
            {
                if (string.Equals(
                    aggregate.Record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
                {
                    return Task.FromResult<OperationRecord?>(aggregate.Record);
                }
            }
            _idempotency.Remove(idempotencyKey);
            foreach (var pair in _operations)
            {
                if (string.Equals(pair.Value.Record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
                {
                    _idempotency[idempotencyKey] = pair.Key;
                    return Task.FromResult<OperationRecord?>(pair.Value.Record);
                }
            }
            return Task.FromResult<OperationRecord?>(null);
        }
    }

    /// <inheritdoc />
    public Task SaveIdempotencyAsync(
        string idempotencyKey, string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_operations.TryGetValue(operationId, out var operation))
                throw new InvalidOperationException(
                    $"Operation '{operationId}' does not exist; refusing to bind an idempotency key.");
            if (!string.Equals(
                operation.Record.IdempotencyKey, idempotencyKey, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Operation '{operationId}' belongs to a different idempotency key.");
            }
            if (_idempotency.TryGetValue(idempotencyKey, out var existing)
                && !string.Equals(existing, operationId, StringComparison.Ordinal)
                && _operations.ContainsKey(existing))
            {
                return Task.CompletedTask; // First live binding wins.
            }
            _idempotency[idempotencyKey] = operationId;
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task StartAsync(OperationRecord record, CancellationToken ct = default)
    {
        OperationStoreSupport.ValidateStart(record);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_operations.ContainsKey(record.OperationId))
                throw new InvalidOperationException(
                    $"Operation '{record.OperationId}' already exists.");
            if (_idempotency.TryGetValue(record.IdempotencyKey, out var existing)
                && _operations.ContainsKey(existing))
            {
                throw new InvalidOperationException(
                    $"Idempotency key '{record.IdempotencyKey}' is already bound to operation '{existing}'.");
            }
            _operations[record.OperationId] = new Aggregate(record, []);
            _idempotency[record.IdempotencyKey] = record.OperationId;
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task UpdateAsync(OperationRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var existing = Require(record.OperationId);
            if (existing.Record.IsTerminal)
                throw new InvalidOperationException("A terminal operation record is immutable.");
            if (record.IsTerminal)
                throw new InvalidOperationException("Use CompleteAsync for a terminal record.");
            _operations[record.OperationId] = existing with { Record = record };
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task AppendEventAsync(
        OperationRecord record,
        OperationEvent evt,
        int historyLimit,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var existing = Require(record.OperationId);
            OperationStoreSupport.ValidateEvent(record, evt, existing.Record);
            var events = existing.Events.Append(evt).ToArray();
            _operations[record.OperationId] = new Aggregate(
                record, OperationEventRetention.Trim(events, historyLimit));
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task CompleteAsync(
        OperationRecord record,
        IReadOnlyList<OperationEvent> history,
        OperationFinishedEvent terminal,
        int historyLimit,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var existing = Require(record.OperationId);
            OperationStoreSupport.ValidateComplete(record, history, terminal, existing.Record);
            var trimmed = OperationEventRetention.Trim(history, historyLimit);
            if (trimmed.Count == 0 || trimmed[^1] is not OperationFinishedEvent kept
                || kept.Sequence != terminal.Sequence)
            {
                throw new InvalidOperationException(
                    "The retained terminal history must end with the terminal event.");
            }
            _operations[record.OperationId] = new Aggregate(record, trimmed);
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OperationRecord>> LoadInflightAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<OperationRecord>>(
                _operations.Values
                    .Select(item => item.Record)
                    .Where(record => !record.IsTerminal)
                    .OrderBy(record => record.StartedAt)
                    .ThenBy(record => record.OperationId, StringComparer.Ordinal)
                    .ToArray());
        }
    }

    /// <inheritdoc />
    public Task<OperationRecord?> LoadAsync(string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            return Task.FromResult(
                _operations.TryGetValue(operationId, out var aggregate)
                    ? aggregate.Record
                    : null);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OperationRecord>> QueryAsync(
        OperationsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(OperationStoreSupport.FilterAndSort(
                _operations.Values.Select(item => item.Record), query));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OperationEvent>> LoadEventsAsync(
        string operationId, long afterSequence, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<OperationEvent>>(
                _operations.TryGetValue(operationId, out var aggregate)
                    ? aggregate.Events
                        .Where(item => item.Sequence > afterSequence)
                        .ToArray()
                    : []);
        }
    }

    /// <inheritdoc />
    public Task<int> PruneAsync(
        int maxRetainedOperations,
        int maxEventsPerOperation,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetainedOperations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEventsPerOperation, 1);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var evicted = OperationStoreSupport.EvictionOrder(
                    _operations.Values.Select(item => item.Record))
                .Take(Math.Max(0,
                    _operations.Values.Count(item => item.Record.IsTerminal)
                    - maxRetainedOperations))
                .ToArray();
            foreach (var record in evicted)
            {
                _operations.Remove(record.OperationId);
                if (_idempotency.TryGetValue(record.IdempotencyKey, out var bound)
                    && string.Equals(bound, record.OperationId, StringComparison.Ordinal))
                {
                    _idempotency.Remove(record.IdempotencyKey);
                }
            }
            foreach (var pair in _operations.ToArray())
            {
                var trimmed = OperationEventRetention.Trim(
                    pair.Value.Events, maxEventsPerOperation);
                if (trimmed.Count != pair.Value.Events.Count)
                    _operations[pair.Key] = pair.Value with { Events = trimmed };
            }
            return Task.FromResult(evicted.Length);
        }
    }

    private Aggregate Require(string operationId) =>
        _operations.TryGetValue(operationId, out var aggregate)
            ? aggregate
            : throw new InvalidOperationException(
                $"Operation '{operationId}' is not present in the store.");

    private sealed record Aggregate(OperationRecord Record, IReadOnlyList<OperationEvent> Events);
}
