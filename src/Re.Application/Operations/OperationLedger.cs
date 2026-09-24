namespace Re.Application.Operations;

/// <summary>One operation the ledger still holds in flight: enough to name it to a person after a
/// restart, never the work itself.</summary>
public sealed record OperationLedgerEntry(
    string OperationId, string Title, DateTimeOffset StartedAt);

/// <summary>A durable set of the operations a daemon is currently running. The session host is
/// otherwise purely in-memory, so a crash erases every live operation object; this ledger is the
/// one thing that survives, and its whole contract is a set difference: an id recorded on start and
/// removed on end, so whatever remains after a restart is exactly what the previous daemon never
/// finished. It never records terminal outcomes — a clean end deletes the row — so it cannot grow
/// without bound and "present" always means "interrupted".</summary>
public interface IOperationLedger
{
    /// <summary>Records that an operation is now in flight, before its work touches the world.</summary>
    Task RecordStartedAsync(
        string operationId, string title, DateTimeOffset startedAt, CancellationToken ct);

    /// <summary>Removes an operation from the in-flight set when it reaches any terminal.</summary>
    Task RecordEndedAsync(string operationId, CancellationToken ct);

    /// <summary>Every operation still recorded in flight — after a restart, exactly those a crash
    /// interrupted.</summary>
    Task<IReadOnlyList<OperationLedgerEntry>> LoadInflightAsync(CancellationToken ct);
}
