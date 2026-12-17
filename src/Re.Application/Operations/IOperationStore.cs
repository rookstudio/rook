using System.Text.Json.Serialization;
using Re.Abi;
using Re.Product.Api;

namespace Re.Application.Operations;

/// <summary>The durable truth of one hosted operation: identity, idempotency binding, lifecycle,
/// generation binding, redacted diagnostics and the canonical typed result payload written once at
/// the terminal commit. Pending prompts, cancellation tokens and subscribers stay host-local.</summary>
public sealed record OperationRecord
{
    /// <summary>Host-issued opaque operation id (<c>op_&lt;ULID&gt;</c>).</summary>
    public string OperationId { get; init; } = string.Empty;

    /// <summary>The client/request key used for duplicate/conflict detection.</summary>
    public string IdempotencyKey { get; init; } = string.Empty;

    /// <summary>The complete request fingerprint paired with <see cref="IdempotencyKey"/>.</summary>
    public string RequestFingerprint { get; init; } = string.Empty;

    /// <summary>The operation kind token (for example <c>content.apply</c>).</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>Human-facing title, redacted before storage.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>The expected typed terminal result contract.</summary>
    public OperationResultContract ResultContract { get; init; } = new(string.Empty);

    /// <summary>The current lifecycle status.</summary>
    public OperationStatus Status { get; init; } = OperationStatus.Pending;

    /// <summary>Last reported progress fraction.</summary>
    public double Fraction { get; init; }

    /// <summary>Last reported progress stage, redacted.</summary>
    public string? Stage { get; init; }

    /// <summary>When the operation was accepted.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>When the operation reached its terminal state.</summary>
    public DateTimeOffset? CompletedAt { get; init; }

    /// <summary>Optional game binding.</summary>
    public string? GameId { get; init; }

    /// <summary>Optional target binding.</summary>
    public string? TargetId { get; init; }

    /// <summary>Optional module binding.</summary>
    public string? ModuleId { get; init; }

    /// <summary>The catalog generation the operation started under.</summary>
    public string CatalogGeneration { get; init; } = string.Empty;

    /// <summary>The catalog digest the operation started under.</summary>
    public string CatalogDigest { get; init; } = string.Empty;

    /// <summary>The last event sequence assigned by the host.</summary>
    public long LastSequence { get; init; }

    /// <summary>The redacted terminal error, if any.</summary>
    public ApiError? Error { get; init; }

    /// <summary>Redacted bounded diagnostics retained with the operation.</summary>
    public IReadOnlyList<ApiDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Canonical JSON text of the typed terminal result, stored once in the ledger. It is
    /// never used as a transport envelope; consumers decode it through
    /// <see cref="OperationResultContracts"/>.</summary>
    public string? ResultPayload { get; init; }

    /// <summary>Whether the record reached a terminal state.</summary>
    [JsonIgnore]
    public bool IsTerminal => Status is OperationStatus.Succeeded
        or OperationStatus.Failed
        or OperationStatus.Canceled
        or OperationStatus.RecoveryRequired;
}

/// <summary>The durable operation store contract: start rows before work runs, monotonic event
/// journals, one atomic terminal commit, idempotency lookup across restart, bounded retention and
/// exact replay materialization. Implementations must treat one operation aggregate write as the
/// atomic unit so a reader never observes a terminal status without its terminal event.</summary>
public interface IOperationStore
{
    /// <summary>Finds the operation already bound to an idempotency key, or null.</summary>
    Task<OperationRecord?> FindIdempotentAsync(string idempotencyKey, CancellationToken ct = default);

    /// <summary>Binds an idempotency key to one operation id. A key already bound to another
    /// operation is left unchanged so a single truth survives retries and recovery repair.</summary>
    Task SaveIdempotencyAsync(
        string idempotencyKey, string operationId, CancellationToken ct = default);

    /// <summary>Creates the durable start row before any work touches the world.</summary>
    Task StartAsync(OperationRecord record, CancellationToken ct = default);

    /// <summary>Updates a non-terminal record summary without appending an event.</summary>
    Task UpdateAsync(OperationRecord record, CancellationToken ct = default);

    /// <summary>Persists one host-sequenced event and the updated record summary.</summary>
    Task AppendEventAsync(
        OperationRecord record,
        OperationEvent evt,
        int historyLimit,
        CancellationToken ct = default);

    /// <summary>Atomically commits the terminal record, its redacted diagnostics/result payload and
    /// the terminal event with the bounded retained journal in one aggregate write.</summary>
    Task CompleteAsync(
        OperationRecord record,
        IReadOnlyList<OperationEvent> history,
        OperationFinishedEvent terminal,
        int historyLimit,
        CancellationToken ct = default);

    /// <summary>Every non-terminal record, so startup can seal interrupted work without replay.</summary>
    Task<IReadOnlyList<OperationRecord>> LoadInflightAsync(CancellationToken ct = default);

    /// <summary>Loads one operation record or null.</summary>
    Task<OperationRecord?> LoadAsync(string operationId, CancellationToken ct = default);

    /// <summary>Queries retained operation records (including terminal history).</summary>
    Task<IReadOnlyList<OperationRecord>> QueryAsync(
        OperationsQuery query, CancellationToken ct = default);

    /// <summary>Loads retained events strictly after <paramref name="afterSequence"/>.</summary>
    Task<IReadOnlyList<OperationEvent>> LoadEventsAsync(
        string operationId, long afterSequence, CancellationToken ct = default);

    /// <summary>Enforces bounded retention: evicts oldest terminal operations and trims oversized
    /// journals while always keeping the terminal event.</summary>
    Task<int> PruneAsync(
        int maxRetainedOperations,
        int maxEventsPerOperation,
        CancellationToken ct = default);
}

/// <summary>Shared helpers for trimming bounded operation journals without dropping the terminal
/// event.</summary>
public static class OperationEventRetention
{
    /// <summary>Returns the retained tail of a journal, always keeping the last event (the terminal
    /// event when one is present) and never retaining more than <paramref name="historyLimit"/>.</summary>
    public static IReadOnlyList<OperationEvent> Trim(
        IReadOnlyList<OperationEvent> events, int historyLimit)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentOutOfRangeException.ThrowIfLessThan(historyLimit, 1);
        if (events.Count <= historyLimit)
            return events.ToArray();
        return events.Skip(events.Count - historyLimit).ToArray();
    }
}
